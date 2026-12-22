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
    private const string MenuHostId = "DropStatus";
    private const string MenuItemId = "LabContextItem";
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
            lab.ProcessId, new ElementLocator(AutomationId: MenuItemId), WaitCondition.Exists);
        shown.Success.Should().BeTrue(shown.Error);

        OperationResult chosen = invoker.Click(
            lab.ProcessId, new ElementLocator(AutomationId: MenuItemId), ClickStyle.RightClick);

        chosen.Success.Should().BeTrue(chosen.Error);
        lab.WaitForName(MenuHostId, "Context item chosen").Should().BeTrue(lab.ReadName(MenuHostId));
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
