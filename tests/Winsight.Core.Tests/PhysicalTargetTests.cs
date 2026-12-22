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
using FlaUI.Core.Definitions;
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

    private static bool Accepts(
        long recipientRoot, long host, long matched, bool reaches, params (long Window, long Owner)[] links) =>
        PointRecipientPolicy.AcceptsForElement(recipientRoot, host, matched, Owners(links), () => reaches);

    [Fact]
    public void The_host_root_is_accepted_without_asking_what_is_at_the_point()
    {
        PointRecipientPolicy.AcceptsForElement(
            Host, Host, Matched, Owners(), () => throw new InvalidOperationException("not needed"))
            .Should().BeTrue();
    }

    [Fact]
    public void The_matched_window_is_accepted_when_the_host_is_unknown()
    {
        Accepts(Matched, 0, Matched, reaches: false).Should().BeTrue();
    }

    [Theory]
    // A modeless dialog, drop-down or menu of the element's window.
    [InlineData(NestedDialog, Host)]
    [InlineData(Dialog, Host)]
    // The owner of the element's window.
    [InlineData(Host, Dialog)]
    public void A_window_linked_by_the_owner_chain_needs_the_element_at_the_point(long recipientRoot, long host)
    {
        (long, long)[] links = { (NestedDialog, Dialog), (Dialog, Host) };

        Accepts(recipientRoot, host, host, reaches: false, links).Should().BeFalse();
        Accepts(recipientRoot, host, host, reaches: true, links).Should().BeTrue();
    }

    [Fact]
    public void The_matched_window_over_a_known_host_needs_the_element_at_the_point()
    {
        Accepts(Matched, Dialog, Matched, reaches: false, (Dialog, Matched)).Should().BeFalse();
        Accepts(Matched, Dialog, Matched, reaches: true, (Dialog, Matched)).Should().BeTrue();
    }

    [Fact]
    public void A_window_linked_to_the_matched_window_of_an_unknown_host_needs_the_element_at_the_point()
    {
        Accepts(Dialog, 0, Matched, reaches: false, (Dialog, Matched)).Should().BeFalse();
        Accepts(Dialog, 0, Matched, reaches: true, (Dialog, Matched)).Should().BeTrue();
    }

    [Fact]
    public void A_window_with_no_owner_link_is_refused_whatever_is_reported_at_the_point()
    {
        // Covers an unrelated window of the same process and a window of another process alike.
        Accepts(Unrelated, Host, Matched, reaches: true, (Dialog, Host)).Should().BeFalse();
        // Two windows that only share an owner are not linked.
        Accepts(NestedDialog, Dialog, Dialog, reaches: true, (NestedDialog, Host), (Dialog, Host)).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, Host, Matched)]
    [InlineData(Unrelated, 0, 0)]
    public void Zero_handles_are_refused(long recipientRoot, long host, long matched)
    {
        Accepts(recipientRoot, host, matched, reaches: true).Should().BeFalse();
    }

    [Fact]
    public void A_cyclic_owner_chain_ends_in_a_refusal()
    {
        Accepts(
            Dialog, Host, Matched, reaches: true,
            (Dialog, NestedDialog), (NestedDialog, Dialog), (Host, Matched), (Matched, Host))
            .Should().BeFalse();
    }

    [Theory]
    // The element's own window, and a non-activating popup whose owner stays in front.
    [InlineData(Dialog, Dialog, true)]
    [InlineData(Host, Dialog, true)]
    // A dialog the application opened over the element's window is not the target.
    [InlineData(NestedDialog, Dialog, false)]
    [InlineData(Dialog, Host, false)]
    [InlineData(Unrelated, Host, false)]
    [InlineData(0, Host, false)]
    [InlineData(Host, 0, false)]
    public void Keys_go_only_to_the_element_window_or_its_owner(long foreground, long element, bool expected)
    {
        PointRecipientPolicy.ForegroundTakesKeys(foreground, element, Owners((NestedDialog, Dialog), (Dialog, Host)))
            .Should().Be(expected);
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

public sealed class ElementIdentityTests
{
    private static readonly ElementIdentity Item = new(42, ControlType.ListItem, "Choice C", new Rectangle(10, 20, 240, 22));

    [Fact]
    public void Two_peers_of_one_element_are_the_same_element()
    {
        ElementPointer.IsSameElement(Item, Item with { }).Should().BeTrue();
    }

    public static TheoryData<string> Differences() => new() { "process", "type", "name", "bounds" };

    [Theory]
    [MemberData(nameof(Differences))]
    public void One_difference_alone_is_another_element(string difference)
    {
        ElementIdentity other = difference switch
        {
            "process" => Item with { ProcessId = 43 },
            "type" => Item with { ControlType = ControlType.Text },
            "name" => Item with { Name = "Choice B" },
            _ => Item with { Bounds = new Rectangle(10, 20, 240, 23) },
        };

        ElementPointer.IsSameElement(Item, other).Should().BeFalse();
    }

    [Theory]
    [InlineData(ControlType.Pane, "")]
    [InlineData(ControlType.Button, "Close")]
    [InlineData(ControlType.ListItem, "")]
    public void A_cover_can_show_the_same_identity_so_only_a_named_list_item_is_accepted(ControlType type, string name)
    {
        ElementIdentity fullWindow = new(42, type, name, new Rectangle(0, 0, 1920, 1040));

        ElementPointer.IsSameElement(fullWindow, fullWindow with { }).Should().BeFalse();
    }

    [Fact]
    public void An_empty_rectangle_never_matches()
    {
        ElementIdentity empty = Item with { Bounds = Rectangle.Empty };

        ElementPointer.IsSameElement(empty, empty).Should().BeFalse();
    }

    [Fact]
    public void Unreadable_values_never_match()
    {
        ElementPointer.IsSameElement(Item with { Name = null }, Item with { Name = null }).Should().BeFalse();
        ElementPointer.IsSameElement(Item with { ControlType = null }, Item with { ControlType = null }).Should().BeFalse();
        ElementPointer.IsSameElement(Item with { ProcessId = 0 }, Item with { ProcessId = 0 }).Should().BeFalse();
    }
}
