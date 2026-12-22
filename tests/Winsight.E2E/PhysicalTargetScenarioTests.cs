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

using System.Diagnostics;
using System.Runtime.InteropServices;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.E2E;

/// <summary>
/// Physical input against a real desktop: refused under a covering window,
/// delivered to a popup of the target, and never changing the window's frame.
/// </summary>
[Trait("Category", "E2E")]
public class PhysicalTargetScenarioTests
{
    private const string CountLabelId = "CountLabel";
    private const string OpenDialogId = "OpenDialogButton";
    private const string NotePromptId = "NotePrompt";
    private const string DialogTitle = "Winsight Sample - Note";
    private const string MenuHostId = "DropStatus";
    private const string MenuItemId = "LabContextItem";
    private const string ComboId = "LabCombo";
    private const string ComboItemId = "LabChoiceC";
    private const string ComboCoveredId = "ComboSelection";
    private const string ChosenText = "Selected: Choice C";
    private const string LabTitle = "Winsight WPF Lab";
    // The drop-down slides open: its items move until the animation ends.
    private const int DropDownSettleMs = 500;
    private const string ToolWindowArgument = "--covering-tool-window";
    private const string HarmlessChord = "Ctrl+Shift+PageDown";
    private const int WindowTimeoutMs = 3000;
    private const int PollMs = 50;

    [Fact]
    public void A_double_click_on_an_element_under_a_covering_window_is_refused()
    {
        using WpfLabSession target = WpfLabSession.Start();
        using WpfLabSession cover = WpfLabSession.Start();
        WindowGeometry.TryResolveTopmostBounds(target.ProcessId, null, out WindowBounds bounds, out string? error)
            .Should().BeTrue(error);
        OperationResult moved = new WindowManager().Apply(
            cover.ProcessId, WindowAction.SetBounds, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        moved.Success.Should().BeTrue(moved.Error);
        ActionInvoker invoker = new();
        OperationResult raised = invoker.SendKeyChord(cover.ProcessId, HarmlessChord);
        raised.Success.Should().BeTrue(raised.Error);

        OperationResult clicked = invoker.Click(
            target.ProcessId, new ElementLocator(AutomationId: MenuHostId), ClickStyle.DoubleClick);

        clicked.Success.Should().BeFalse();
        clicked.Error.Should().StartWith("point_occluded:");
    }

    [Fact]
    public void A_double_click_under_a_modal_dialog_is_refused_while_the_dialog_stays_usable()
    {
        string executablePath = SampleAppLocator.ResolveExecutablePath();
        File.Exists(executablePath).Should().BeTrue($"the sample app must be built (looked at: {executablePath})");
        using Process process = Process.Start(new ProcessStartInfo(executablePath) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Failed to start sample app.");
        try
        {
            ElementWaiter waiter = new();
            OperationResult ready = waiter.Wait(
                process.Id, new ElementLocator(AutomationId: CountLabelId), WaitCondition.Exists,
                cancellationToken: TestContext.Current.CancellationToken);
            ready.Success.Should().BeTrue(ready.Error);
            WindowGeometry.TryResolveTopmostBounds(process.Id, null, out WindowBounds bounds, out string? error)
                .Should().BeTrue(error);
            ActionInvoker invoker = new();
            OperationResult opened = invoker.Click(process.Id, new ElementLocator(AutomationId: OpenDialogId));
            opened.Success.Should().BeTrue(opened.Error);
            OperationResult shown = waiter.Wait(
                process.Id, new ElementLocator(AutomationId: NotePromptId), WaitCondition.Exists,
                cancellationToken: TestContext.Current.CancellationToken);
            shown.Success.Should().BeTrue(shown.Error);
            OperationResult moved = new WindowManager().Apply(
                process.Id, WindowAction.SetBounds, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                DialogTitle);
            moved.Success.Should().BeTrue(moved.Error);

            OperationResult covered = invoker.Click(
                process.Id, new ElementLocator(AutomationId: CountLabelId), ClickStyle.DoubleClick);
            OperationResult inside = invoker.Click(
                process.Id, new ElementLocator(AutomationId: NotePromptId), ClickStyle.DoubleClick);

            covered.Success.Should().BeFalse();
            covered.Error.Should().StartWith("point_occluded:").And.Contain("dialog");
            inside.Success.Should().BeTrue(inside.Error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public void An_owned_modeless_window_over_the_element_refuses_the_click_and_the_drag()
    {
        using WpfLabSession lab = WpfLabSession.Start(ToolWindowArgument);
        ActionInvoker invoker = new();
        ElementLocator covered = new(AutomationId: MenuHostId);

        OperationResult clicked = invoker.Click(lab.ProcessId, covered, ClickStyle.DoubleClick);
        OperationResult dragged = invoker.Drag(
            lab.ProcessId, DragEndpoint.ForElement(covered), DragEndpoint.ForElement(covered, offsetX: 40));

        clicked.Success.Should().BeFalse();
        clicked.Error.Should().StartWith("point_occluded:");
        dragged.Success.Should().BeFalse();
        dragged.Error.Should().StartWith("point_occluded:");
    }

    [Fact]
    public void A_context_menu_item_is_still_clickable()
    {
        using WpfLabSession lab = WpfLabSession.Start();
        ActionInvoker invoker = new();
        OperationResult raised = invoker.SendKeyChord(lab.ProcessId, HarmlessChord);
        raised.Success.Should().BeTrue(raised.Error);
        OperationResult opened = invoker.Click(
            lab.ProcessId, new ElementLocator(AutomationId: MenuHostId), ClickStyle.RightClick);
        opened.Success.Should().BeTrue(opened.Error);
        OperationResult shown = new ElementWaiter().Wait(
            lab.ProcessId, new ElementLocator(AutomationId: MenuItemId), WaitCondition.Exists,
                cancellationToken: TestContext.Current.CancellationToken);
        shown.Success.Should().BeTrue(shown.Error);

        OperationResult chosen = invoker.Click(
            lab.ProcessId, new ElementLocator(AutomationId: MenuItemId), ClickStyle.RightClick);

        chosen.Success.Should().BeTrue(chosen.Error);
        lab.WaitForName(MenuHostId, "Context item chosen").Should().BeTrue(lab.ReadName(MenuHostId));
    }

    [Fact]
    public void An_item_of_an_open_combo_box_found_through_the_main_window_is_clicked()
    {
        using WpfLabSession lab = WpfLabSession.Start();
        ActionInvoker invoker = OpenDropDown(lab);

        OperationResult chosen = invoker.Click(
            lab.ProcessId, new ElementLocator(AutomationId: ComboItemId), windowTitle: LabTitle);

        chosen.Success.Should().BeTrue(chosen.Error);
        lab.WaitForName(ComboCoveredId, ChosenText).Should().BeTrue(lab.ReadName(ComboCoveredId));
    }

    [Fact]
    public void An_element_under_an_open_drop_down_is_refused()
    {
        using WpfLabSession lab = WpfLabSession.Start();
        ActionInvoker invoker = OpenDropDown(lab);

        OperationResult clicked = invoker.Click(
            lab.ProcessId, new ElementLocator(AutomationId: ComboCoveredId), windowTitle: LabTitle);

        clicked.Success.Should().BeFalse();
        clicked.Error.Should().StartWith("point_occluded:");
    }

    private static ActionInvoker OpenDropDown(WpfLabSession lab)
    {
        ActionInvoker invoker = new();
        OperationResult raised = invoker.SendKeyChord(lab.ProcessId, HarmlessChord);
        raised.Success.Should().BeTrue(raised.Error);
        OperationResult opened = invoker.Click(lab.ProcessId, new ElementLocator(AutomationId: ComboId));
        opened.Success.Should().BeTrue(opened.Error);
        OperationResult shown = new ElementWaiter().Wait(
            lab.ProcessId, new ElementLocator(AutomationId: ComboItemId), WaitCondition.Exists,
            cancellationToken: TestContext.Current.CancellationToken);
        shown.Success.Should().BeTrue(shown.Error);
        Thread.Sleep(DropDownSettleMs);
        return invoker;
    }

    [Fact]
    public void A_maximized_window_stays_maximized_after_a_key_chord()
    {
        using WpfLabSession lab = WpfLabSession.Start();
        OperationResult maximized = new WindowManager().Apply(lab.ProcessId, WindowAction.Maximize);
        maximized.Success.Should().BeTrue(maximized.Error);
        using Process process = Process.GetProcessById(lab.ProcessId);
        process.Refresh();
        IntPtr window = process.MainWindowHandle;
        Stopwatch waited = Stopwatch.StartNew();
        while (!IsZoomed(window) && waited.ElapsedMilliseconds < WindowTimeoutMs)
        {
            Thread.Sleep(PollMs);
        }
        IsZoomed(window).Should().BeTrue();

        OperationResult sent = new ActionInvoker().SendKeyChord(lab.ProcessId, HarmlessChord);

        sent.Success.Should().BeTrue(sent.Error);
        IsZoomed(window).Should().BeTrue();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hwnd);
}
