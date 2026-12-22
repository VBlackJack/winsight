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
using FlaUI.Core.Input;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>Which window under the point counts as the element that was asked for.</summary>
public sealed class ElementRecipientPolicyTests
{
    private const long Host = 0x100;
    private const long Matched = 0x200;
    private const long Dialog = 0x300;
    private const long NestedDialog = 0x301;
    private const long Unrelated = 0x400;

    private static Func<long, long> Owners(params (long Window, long Owner)[] links) =>
        window => links.FirstOrDefault(link => link.Window == window).Owner;

    [Theory]
    [InlineData(Host)]
    [InlineData(Matched)]
    public void The_host_root_and_the_matched_window_are_accepted(long recipientRoot)
    {
        // A menu or popup is its own root: it is the host of the element found under its owner's tree.
        PointRecipientPolicy.AcceptsForElement(recipientRoot, Host, Matched, elementWindowEnabled: true, Owners()).Should().BeTrue();
    }

    [Fact]
    public void A_dialog_owned_by_the_target_is_accepted_through_the_chain()
    {
        PointRecipientPolicy.AcceptsForElement(
            NestedDialog, Host, Host, elementWindowEnabled: true, Owners((NestedDialog, Dialog), (Dialog, Host))).Should().BeTrue();
    }

    [Fact]
    public void A_menu_over_an_enabled_owner_is_accepted()
    {
        PointRecipientPolicy.AcceptsForElement(
            Dialog, Host, Host, elementWindowEnabled: true, Owners((Dialog, Host))).Should().BeTrue();
    }

    [Fact]
    public void A_modal_dialog_over_its_disabled_owner_is_refused()
    {
        PointRecipientPolicy.AcceptsForElement(
            Dialog, Host, Host, elementWindowEnabled: false, Owners((Dialog, Host))).Should().BeFalse();
    }

    [Fact]
    public void An_element_of_the_modal_dialog_itself_is_accepted_although_its_owner_is_disabled()
    {
        // Found under the owner's tree: the matched window is the disabled owner, the host is the dialog.
        PointRecipientPolicy.AcceptsForElement(
            Dialog, Dialog, Host, elementWindowEnabled: true, Owners((Dialog, Host))).Should().BeTrue();
    }

    [Theory]
    [InlineData(NestedDialog)]
    [InlineData(Dialog)]
    public void An_element_in_a_popup_of_the_modal_dialog_is_accepted(long hostRoot)
    {
        // The popup is the recipient; the element is hosted by it or by the dialog that owns it.
        PointRecipientPolicy.AcceptsForElement(
            NestedDialog, hostRoot, Host, elementWindowEnabled: true,
            Owners((NestedDialog, Dialog), (Dialog, Host))).Should().BeTrue();
    }

    [Fact]
    public void The_owner_of_the_target_is_accepted()
    {
        PointRecipientPolicy.AcceptsForElement(Unrelated, Dialog, Dialog, elementWindowEnabled: true, Owners((Dialog, Unrelated)))
            .Should().BeTrue();
    }

    [Fact]
    public void A_window_with_no_owner_link_is_refused_whatever_its_process()
    {
        // Covers an unrelated window of the same process and a window of another process alike.
        PointRecipientPolicy.AcceptsForElement(Unrelated, Host, Matched, elementWindowEnabled: true, Owners((Dialog, Host))).Should().BeFalse();
    }

    [Fact]
    public void Two_windows_that_only_share_an_owner_are_not_linked()
    {
        PointRecipientPolicy.AcceptsForElement(
            NestedDialog, Dialog, Dialog, elementWindowEnabled: true, Owners((NestedDialog, Host), (Dialog, Host))).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, Host, Matched)]
    [InlineData(Unrelated, 0, 0)]
    public void Zero_handles_are_refused(long recipientRoot, long host, long matched)
    {
        PointRecipientPolicy.AcceptsForElement(recipientRoot, host, matched, elementWindowEnabled: true, Owners()).Should().BeFalse();
    }

    [Fact]
    public void A_cyclic_owner_chain_ends_in_a_refusal()
    {
        PointRecipientPolicy.AcceptsForElement(
            Dialog, Host, Matched, elementWindowEnabled: true, Owners((Dialog, NestedDialog), (NestedDialog, Dialog), (Host, Matched), (Matched, Host)))
            .Should().BeFalse();
    }

    [Theory]
    [InlineData(-1920, 0, true)]
    [InlineData(1919, 1079, true)]
    [InlineData(1920, 0, false)]
    [InlineData(0, 1080, false)]
    [InlineData(-1921, 0, false)]
    [InlineData(int.MinValue, int.MaxValue, false)]
    public void Points_outside_the_virtual_desktop_are_recognised(int x, int y, bool expected)
    {
        PointRecipientPolicy.IsOnDesktop(x, y, new VirtualDesktopBounds(-1920, 0, 3840, 1080))
            .Should().Be(expected);
    }
}

[Collection("DesktopInputLease")]
public sealed class PointerExtremeAndDragTests
{
    private static readonly Point From = new(100, 100);
    private static readonly Point Over = new(200, 150);
    private static readonly DragTiming Timing = new(10, 20, 30, 40);

    [Fact]
    public void An_extreme_pointer_position_is_reported_as_moved()
    {
        ScriptedPointer pointer = new() { LandsAt = new Point(int.MinValue, int.MaxValue) };

        OperationResult? refusal = PointerDispatch.Click(new Point(1, -1), ClickStyle.Primary, settleMs: 0, driver: pointer);

        refusal!.Error.Should().StartWith($"{PointerDispatch.CursorMovedCode}:");
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void Extreme_wheel_turns_are_refused_without_overflowing(int notches)
    {
        PointerDispatch.ValidateScroll(notches).Should().Contain("delta");
    }

    [Fact]
    public void A_drag_checks_the_recipient_after_the_move_and_before_the_press()
    {
        ScriptedPointer pointer = new();

        OperationResult? refusal = PointerDispatch.Drag(
            From, new[] { Over }, Timing,
            revalidate: () => { pointer.Calls.Add("check"); return null; },
            driver: pointer);

        refusal.Should().BeNull();
        pointer.Calls.Should().Equal(
            "move 100,100", "wait 10", "check", "down Left", "wait 20", "move 200,150", "wait 30", "wait 40", "up Left");
    }

    [Fact]
    public void A_drag_onto_a_covered_source_presses_nothing()
    {
        ScriptedPointer pointer = new();

        OperationResult? refusal = PointerDispatch.Drag(
            From, new[] { Over }, Timing, revalidate: () => "covered", driver: pointer);

        refusal!.Error.Should().Be("covered");
        pointer.Calls.Should().Equal("move 100,100", "wait 10");
    }

    [Fact]
    public void A_drag_whose_pointer_did_not_arrive_presses_nothing()
    {
        ScriptedPointer pointer = new() { LandsAt = new Point(700, 700) };

        OperationResult? refusal = PointerDispatch.Drag(From, new[] { Over }, Timing, driver: pointer);

        refusal!.Error.Should().StartWith($"{PointerDispatch.CursorMovedCode}:");
        pointer.Calls.Should().NotContain(call => call.StartsWith("down", StringComparison.Ordinal));
    }

    [Fact]
    public void A_drag_releases_the_button_when_a_move_throws()
    {
        ScriptedPointer pointer = new() { ThrowOnMoveTo = Over };

        Action drag = () => PointerDispatch.Drag(From, new[] { Over }, Timing, driver: pointer);

        drag.Should().Throw<InvalidOperationException>();
        pointer.Calls.Should().EndWith("up Left");
    }

    [Fact]
    public void The_double_click_guard_is_waited_before_the_checks()
    {
        ScriptedPointer pointer = new() { GuardMs = 500 };

        PointerDispatch.Click(
            From, ClickStyle.Primary, settleMs: 10,
            revalidate: () => { pointer.Calls.Add("check"); return null; },
            driver: pointer);

        pointer.Calls.Should().Equal("move 100,100", "wait 10", "wait 500", "check", "click Left");
    }

    [Fact]
    public void A_refusal_found_after_the_settle_keeps_its_data()
    {
        int checks = 0;
        OperationResult covered = OperationResult.FailureWith("point_occluded: covered", new { occluderProcessId = 7 });
        ScriptedPointer pointer = new();

        OperationResult? refusal = PointerDispatch.Guarded(
            () => ++checks == 1 ? null : covered,
            revalidate => PointerDispatch.Click(From, ClickStyle.Primary, revalidate: revalidate, driver: pointer));

        refusal.Should().BeSameAs(covered);
        pointer.Calls.Should().NotContain(call => call.StartsWith("click", StringComparison.Ordinal));
    }

    [Fact]
    public void A_refusal_before_the_move_leaves_the_pointer_alone()
    {
        ScriptedPointer pointer = new();

        PointerDispatch.Guarded(
            () => OperationResult.Failure("point_occluded: covered"),
            revalidate => PointerDispatch.Click(From, ClickStyle.Primary, revalidate: revalidate, driver: pointer));

        pointer.Calls.Should().BeEmpty();
    }

    [Fact]
    public void An_out_of_bounds_refusal_carries_its_code_and_the_window_size()
    {
        OperationResult refusal = WindowGeometry.OutOfBounds("too far", new WindowBounds(0, 0, 800, 600));

        refusal.Error.Should().Be("point_out_of_bounds: too far");
        refusal.Data.Should().BeEquivalentTo(new { code = "point_out_of_bounds", width = 800, height = 600 });
    }

    [Theory]
    [InlineData("click")]
    [InlineData("scroll")]
    [InlineData("drag")]
    public void A_pointer_moved_while_the_target_was_checked_presses_nothing(string operation)
    {
        ScriptedPointer pointer = new();
        Func<string?> revalidate = () =>
        {
            pointer.MoveTo(new Point(700, 700));
            return null;
        };

        OperationResult? refusal = operation switch
        {
            "click" => PointerDispatch.Click(From, ClickStyle.Primary, revalidate: revalidate, driver: pointer),
            "scroll" => PointerDispatch.Scroll(From, 1, false, revalidate: revalidate, driver: pointer),
            _ => PointerDispatch.Drag(From, new[] { Over }, Timing, revalidate, pointer),
        };

        refusal!.Error.Should().StartWith($"{PointerDispatch.CursorMovedCode}:");
        pointer.Calls.Should().OnlyContain(call => call.StartsWith("move", StringComparison.Ordinal) ||
            call.StartsWith("wait", StringComparison.Ordinal));
    }

    private sealed class ScriptedPointer : IPointerDriver
    {
        public List<string> Calls { get; } = new();

        public Point? LandsAt { get; init; }

        public Point? ThrowOnMoveTo { get; init; }

        public int GuardMs { get; init; }

        public Point Position { get; private set; }

        public PointerMoveResult MoveTo(Point point)
        {
            if (point == ThrowOnMoveTo)
            {
                throw new InvalidOperationException("move failed");
            }
            Position = LandsAt ?? point;
            Calls.Add($"move {point.X},{point.Y}");
            return new PointerMoveResult(1, 0, point.X, point.Y, new VirtualDesktopBounds(0, 0, 1920, 1080));
        }

        public void Wait(int milliseconds) => Calls.Add($"wait {milliseconds}");

        public void Click(MouseButton button) => Calls.Add($"click {button}");

        public void DoubleClick(MouseButton button) => Calls.Add($"double {button}");

        public void Scroll(int notches, bool horizontal) => Calls.Add($"scroll {notches}");

        public void Down(MouseButton button) => Calls.Add($"down {button}");

        public void Up(MouseButton button) => Calls.Add($"up {button}");

        public int DoubleClickGuardMs(MouseButton button) => GuardMs;
    }
}

public sealed class ClickPacerTests
{
    private const int DoubleClickMs = 500;
    private static readonly Point Spot = new(100, 100);

    private long _now = 10_000;

    private ClickPacer Pacer() => new(() => _now, () => DoubleClickMs, () => new Size(4, 4));

    [Fact]
    public void A_first_click_waits_for_nothing()
    {
        Pacer().DelayFor(MouseButton.Left, Spot).Should().Be(0);
    }

    [Fact]
    public void A_second_click_in_the_same_spot_waits_past_the_double_click_time()
    {
        ClickPacer pacer = Pacer();
        pacer.Record(MouseButton.Left, Spot);
        _now += 200;

        pacer.DelayFor(MouseButton.Left, new Point(102, 98)).Should().BeGreaterThan(DoubleClickMs - 200);
    }

    [Theory]
    [InlineData(MouseButton.Right, 100, 0)]
    [InlineData(MouseButton.Left, 140, 0)]
    [InlineData(MouseButton.Left, 100, 2000)]
    public void Another_button_place_or_a_later_click_waits_for_nothing(MouseButton button, int x, int elapsedMs)
    {
        ClickPacer pacer = Pacer();
        pacer.Record(MouseButton.Left, Spot);
        _now += elapsedMs;

        pacer.DelayFor(button, new Point(x, 100)).Should().Be(0);
    }
}
