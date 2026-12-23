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

using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.UIA3;
using Winsight.Core.Models;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>The call each click pattern of an element would make, each read only when asked.</summary>
internal sealed record BackgroundClickPatterns(
    Func<Action?> Invoke, Func<Action?> Toggle, Func<Action?> SelectItem, Func<Action?> ExpandCollapse);

/// <summary>
/// Actions made of UI Automation pattern calls only: a person may be using the
/// desktop, so none takes the focus, raises a window, moves the pointer or sends
/// a key, and none falls back to one that does.
/// </summary>
public sealed partial class ActionInvoker
{
    /// <summary>Error code of an action that no pattern call can do.</summary>
    public const string BackgroundUnsupportedCode = "background_unsupported";

    private const string ClickToolName = "click_element";
    private const string TypeToolName = "type_text";
    private const string SelectToolName = "select_item";

    /// <summary>
    /// Click through the Invoke pattern, then Toggle, then SelectionItem, then
    /// ExpandCollapse. A double or right click needs the pointer and is refused.
    /// </summary>
    public OperationResult ClickInBackground(
        int processId,
        ElementLocator locator,
        ClickStyle style = ClickStyle.Primary,
        string? windowTitle = null,
        RaisedWindowCheck? raisedCheck = null)
    {
        if (BackgroundClickRefusal(style) is { } refused)
        {
            return refused;
        }
        return RunInBackground(processId, locator, windowTitle, (_, element, _) => DispatchInBackground(
            ChooseBackgroundClick(ClickPatternsOf(element)),
            ClickToolName,
            "the element exposes no Invoke, Toggle, SelectionItem or ExpandCollapse pattern.",
            () => ScrollIntoViewIfOffscreen(element)), raisedCheck);
    }

    /// <summary>Set the value through a writable Value pattern; never in a password field or a WebView2 surface.</summary>
    public OperationResult TypeInBackground(
        int processId,
        ElementLocator locator,
        string text,
        string? windowTitle = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return RunInBackground(processId, locator, windowTitle, (automation, element, _) =>
        {
            if (FocusedElementReader.WebView2EvidenceFor(automation, element) is { Count: > 0 } evidence)
            {
                return OperationResult.Failure(
                    WebView2InputRefusal("The located element", evidence, canOverride: false));
            }
            return SetValueInBackground(
                SafeUiaProperties.GetIsPassword(element),
                () => WritableValueOf(element, text),
                () => ScrollIntoViewIfOffscreen(element));
        });
    }

    /// <summary>Select an item as <see cref="SelectItem(int, ElementLocator, ItemNameMatcher, string?)"/> does, without focus.</summary>
    public OperationResult SelectItemInBackground(
        int processId,
        ElementLocator locator,
        ItemNameMatcher matcher,
        string? windowTitle = null)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        return RunInBackground(processId, locator, windowTitle, (_, container, window) =>
        {
            // Read before the selection: it may close the window that holds the container.
            string controlType = container.Properties.ControlType.ValueOrDefault.ToString();
            return SelectInBackground(
                ClosesByClick(container),
                $"Selection of the item {matcher.Description} failed in {controlType}",
                () => ScrollIntoViewIfOffscreen(container),
                () => SelectIn(
                    container, matcher, static _ => { }, () => new WindowReadGuard(window, processId)));
        });
    }

    /// <summary>The refusal of a click style that only the pointer can do, else null.</summary>
    public static OperationResult? BackgroundClickRefusal(ClickStyle style) =>
        style == ClickStyle.Primary
            ? null
            : BackgroundUnsupported("a double or right click needs the pointer.", ClickToolName);

    internal static Action? ChooseBackgroundClick(BackgroundClickPatterns patterns) =>
        patterns.Invoke() ?? patterns.Toggle() ?? patterns.SelectItem() ?? patterns.ExpandCollapse();

    internal static OperationResult SetValueInBackground(
        bool isPassword, Func<Action?> writableValue, Action beforeDispatch) =>
        isPassword
            ? BackgroundUnsupported("a password field is never written in the background.", TypeToolName)
            : DispatchInBackground(
                writableValue(), TypeToolName, "the element has no writable Value pattern.", beforeDispatch);

    // The call is chosen before anything moves: a refusal leaves the window as it was.
    internal static OperationResult DispatchInBackground(
        Action? call, string tool, string missing, Action beforeDispatch)
    {
        if (call is null)
        {
            return BackgroundUnsupported(missing, tool);
        }
        beforeDispatch();
        call();
        return OperationResult.OkWith(new { background = true });
    }

    internal static OperationResult SelectInBackground(
        bool closesByClick, string failure, Action beforeDispatch, Func<OperationResult> select)
    {
        if (closesByClick)
        {
            return BackgroundUnsupported("this drop-down list closes with a pointer click.", SelectToolName);
        }
        beforeDispatch();
        try
        {
            return MarkBackground(select());
        }
        // A combo box or an item may lack the pattern: FlaUI says so only when asked to use it.
        catch (PatternNotSupportedException)
        {
            return BackgroundUnsupported("the container or item lacks a pattern the selection needs.", SelectToolName);
        }
        catch (COMException ex)
        {
            return OperationResult.Failure($"{failure} ({ex.Message}).");
        }
    }

    internal static OperationResult MarkBackground(OperationResult result) =>
        result is { Success: true, Data: SelectItemResult selected }
            ? OperationResult.OkWith(new { selectedName = selected.SelectedName, background = true })
            : result;

    private static OperationResult BackgroundUnsupported(string reason, string tool) =>
        OperationResult.FailureWith(
            $"{BackgroundUnsupportedCode}: {reason} Nothing was sent. Call {tool} without backgroundOnly " +
            "to act with the focus, the pointer or the keyboard.",
            new { code = BackgroundUnsupportedCode, retryable = false });

    // ScrollIntoViewIfOffscreen is safe here: it only calls the ScrollItem pattern,
    // and no client of this process focuses a target before a pattern call.
    private static OperationResult RunInBackground(
        int processId,
        ElementLocator locator,
        string? windowTitle,
        Func<UIA3Automation, AutomationElement, IntPtr, OperationResult> act,
        RaisedWindowCheck? raisedCheck = null)
    {
        if (CheckInputIntegrity(processId, out _) is { } blocked)
        {
            return blocked;
        }
        using DesktopInputLease desktopLease = DesktopInputLease.AcquireWithoutInput();
        lock (DesktopInputGate)
        {
            using UIA3Automation automation = UiaClient.Create();
            ElementSearchResult search = ElementFinder.FindSingle(automation, processId, locator, windowTitle);
            return search.Found
                ? AfterRaisedCheck(
                    raisedCheck, processId, search.Match!.WindowHandle,
                    () => act(automation, search.Element!, search.Match.WindowHandle))
                : OperationResult.FailureWith(search.Error!, search.Candidates);
        }
    }

    private static BackgroundClickPatterns ClickPatternsOf(AutomationElement element) => new(
        () => element.Patterns.Invoke.PatternOrDefault is { } invoke ? invoke.Invoke : null,
        () => element.Patterns.Toggle.PatternOrDefault is { } toggle ? toggle.Toggle : null,
        () => element.Patterns.SelectionItem.PatternOrDefault is { } item ? item.Select : null,
        () => ExpandOrCollapse(element));

    // What a click does on an expander or a drop-down: it flips the state.
    private static Action? ExpandOrCollapse(AutomationElement element)
    {
        if (element.Patterns.ExpandCollapse.PatternOrDefault is not { } pattern)
        {
            return null;
        }
        return pattern.ExpandCollapseState.ValueOrDefault switch
        {
            ExpandCollapseState.LeafNode => null,
            ExpandCollapseState.Expanded => pattern.Collapse,
            _ => pattern.Expand,
        };
    }

    private static Action? WritableValueOf(AutomationElement element, string text) =>
        element.Patterns.Value.PatternOrDefault is { } value && !value.IsReadOnly.ValueOrDefault
            ? () => value.SetValue(text)
            : null;
}
