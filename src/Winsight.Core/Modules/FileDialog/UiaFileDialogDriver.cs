// Copyright 2026 Julien Bombled
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using FlaUIControlType = FlaUI.Core.Definitions.ControlType;

namespace Winsight.Core.Modules.FileDialog;

/// <summary><see cref="IFileDialogDriver"/> over UI Automation and Win32.</summary>
internal sealed class UiaFileDialogDriver : IFileDialogDriver, IDisposable
{
    private const string ConfirmButtonAutomationId = "1";

    // 1148: Open/Save combo, 1001: common item dialog Save, 1152: folder picker.
    private static readonly string[] FileNameEditAutomationIds = ["1148", "1001", "1152"];
    private static readonly string[] FileNameFallbacks = ["File name:", "Nom du fichier :", "File name", "Nom du fichier"];
    private static readonly string[] ConfirmButtonFallbacks = ["Open", "Save", "Ouvrir", "Enregistrer", "Select Folder", "Sélectionner un dossier"];
    private static readonly FlaUIControlType[] ButtonTypes = [FlaUIControlType.Button, FlaUIControlType.SplitButton];

    private readonly WindowDiscovery _discovery;
    private UIA3Automation? _automation;

    public UiaFileDialogDriver(WindowDiscovery discovery) => _discovery = discovery;

    private UIA3Automation Automation => _automation ??= UiaClient.Create();

    public IReadOnlyList<WindowDescriptor> ListWindows(int processId) => _discovery.List(processId);

    public bool HasFileNameEdit(long windowHandle) =>
        FindEdit(windowHandle, enabledOnly: false) is not null;

    public bool IsEnabled(long windowHandle) => IsWindowEnabled(new IntPtr(windowHandle));

    public IFileDialogControl? FindFileNameEdit(long windowHandle) => FindEdit(windowHandle, enabledOnly: true);

    public IFileDialogControl? FindConfirmButton(long windowHandle) =>
        Find(windowHandle, ButtonTypes, [ConfirmButtonAutomationId], ConfirmButtonFallbacks, enabledOnly: true);

    public bool TrySetValue(IFileDialogControl control, string value, bool takeFocus) =>
        SafeUiaProperties.Read(() =>
        {
            AutomationElement element = Element(control);
            FlaUI.Core.Patterns.IValuePattern? pattern = element.Patterns.Value.PatternOrDefault;
            if (pattern is null || pattern.IsReadOnly.ValueOrDefault) return false;
            if (takeFocus) UiaClient.FocusBeforePattern(element);
            pattern.SetValue(value);
            return true;
        }, false);

    public string? ReadValue(IFileDialogControl control) => SafeUiaProperties.GetValue(Element(control));

    public bool TryInvoke(IFileDialogControl control, bool takeFocus) =>
        SafeUiaProperties.Read(() =>
        {
            AutomationElement element = Element(control);
            // A split button may publish Invoke only on its main part, next to the drop-down.
            FlaUI.Core.Patterns.IInvokePattern? pattern = element.Patterns.Invoke.PatternOrDefault
                ?? element.FindAllChildren()
                    .Where(child => child.Patterns.ExpandCollapse.PatternOrDefault is null)
                    .Select(child => child.Patterns.Invoke.PatternOrDefault)
                    .FirstOrDefault(found => found is not null);
            if (pattern is null) return false;
            if (takeFocus) UiaClient.FocusBeforePattern(element);
            pattern.Invoke();
            return true;
        }, false);

    public OperationResult? CheckInputAllowed(int processId) =>
        ActionInvoker.CheckInputIntegrity(processId, out _);

    public IDisposable AcquireInput() => DesktopInputLease.Acquire();

    public OperationResult? Focus(int processId, long windowHandle)
    {
        WindowFocusResult focus = WindowFocus.FocusWindow(new IntPtr(windowHandle), "file dialog", processId);
        return focus.Success ? null : focus.ToOperationResult();
    }

    public bool IsForeground(long windowHandle) => GetForegroundWindow() == new IntPtr(windowHandle);

    public bool FocusControl(IFileDialogControl control) =>
        SafeUiaProperties.Read(() =>
        {
            AutomationElement element = Element(control);
            // Synthetic keys inside WebView2 have crashed the text input host.
            if (FocusedElementReader.WebView2EvidenceFor(Automation, element) is { Count: > 0 }) return false;
            element.Focus();
            return SafeUiaProperties.GetHasKeyboardFocus(element);
        }, false);

    public void SelectAll() => KeyChordDispatcher.Dispatch([VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A]);

    public void SendStroke(TextStroke stroke) => TextTyper.SendStroke(stroke);

    public bool TryClick(IFileDialogControl control, long windowHandle) =>
        SafeUiaProperties.Read(() =>
        {
            AutomationElement element = Element(control);
            Rectangle bounds = element.BoundingRectangle;
            if (!element.TryGetClickablePoint(out Point point))
            {
                point = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            }
            // Being in the foreground does not stop a topmost window from covering the button.
            long hostRoot = ElementPointer.HostRoot(Automation, element);
            return PointerDispatch.Guarded(
                () => ElementPointer.Refusal(
                    bounds.Width, bounds.Height, point, hostRoot, windowHandle,
                    () => ElementPointer.PointReaches(Automation, element, point)),
                recheck => PointerDispatch.Click(
                    point,
                    ClickStyle.Primary,
                    revalidate: () => recheck() ?? (IsForeground(windowHandle) ? null : TextTyper.ForegroundChangedCode))) is null;
        }, false);

    public void Dispose() => _automation?.Dispose();

    private Control? FindEdit(long windowHandle, bool enabledOnly) =>
        Find(windowHandle, [FlaUIControlType.Edit], FileNameEditAutomationIds, FileNameFallbacks, enabledOnly);

    /// <summary>
    /// The one control under the window matching an id, else a name.
    /// Ids are tried in order; several matches for one of them count as none.
    /// </summary>
    private Control? Find(
        long windowHandle,
        IReadOnlyList<FlaUIControlType> types,
        IReadOnlyList<string> automationIds,
        IReadOnlyList<string> names,
        bool enabledOnly)
    {
        try
        {
            AutomationElement window = Automation.FromHandle(new IntPtr(windowHandle));
            AutomationElement[] controls = types
                .SelectMany(type => window.FindAllDescendants(factory => factory.ByControlType(type)))
                .Where(element => !enabledOnly || SafeUiaProperties.GetIsEnabled(element))
                .ToArray();
            AutomationElement? found =
                Single(controls, SafeUiaProperties.GetAutomationId, automationIds)
                ?? Single(controls, SafeUiaProperties.GetName, names);
            return found is null ? null : new Control(found);
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            // The window closed while it was being searched.
            return null;
        }
    }

    private static AutomationElement? Single(
        IReadOnlyList<AutomationElement> controls,
        Func<AutomationElement, string> read,
        IReadOnlyList<string> wanted) =>
        wanted
            .Select(value => controls.Where(c => string.Equals(read(c), value, StringComparison.OrdinalIgnoreCase)).ToArray())
            .FirstOrDefault(matches => matches.Length == 1)?[0];

    private static AutomationElement Element(IFileDialogControl control) => ((Control)control).Element;

    private sealed record Control(AutomationElement Element) : IFileDialogControl;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr hWnd);
}
