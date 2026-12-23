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
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.EventHandlers;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Identifiers;
using FlaUI.Core.Patterns;
using FlaUI.Core.Patterns.Infrastructure;
using FlaUI.UIA3;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

#pragma warning disable CA2201 // Simulates runtime-originated COM failures.

namespace Winsight.Core.Tests;

/// <summary>A window that does not answer ends its walk, and nothing made up of fallbacks comes out of it.</summary>
public sealed class SilentWindowTests
{
    private const int UiaTimeout = unchecked((int)0x80131505);
    private const int UnspecifiedFailure = unchecked((int)0x80004005);
    private const int Process = 7;
    private const int BusyForMs = 1000;
    private const int ListControlTypeId = 50008;
    private const int ComboBoxControlTypeId = 50003;
    private const int TabControlTypeId = 50018;

    private sealed class Desktop
    {
        public long Clock { get; set; }

        public HashSet<IntPtr> Silent { get; } = [];

        public HashSet<IntPtr> Closed { get; } = [];

        public Dictionary<IntPtr, uint> Threads { get; } = [];

        /// <summary>How long a busy window takes to answer a probe.</summary>
        public Dictionary<IntPtr, int> BusyMs { get; } = [];

        public WindowProbes Probes => new(
            (window, timeoutMs) => !Silent.Contains(window) && BusyMs.GetValueOrDefault(window) <= timeoutMs,
            window => !Closed.Contains(window),
            window => Threads.GetValueOrDefault(window, (uint)window.ToInt64()),
            () => Clock);
    }

    private sealed class Node
    {
        public Func<string> Name { get; init; } = static () => "node";

        public Func<Node[]> Children { get; init; } = static () => [];
    }

    private static COMException Timeout() => new("timeout", UiaTimeout);

    private static WindowIdentity Window(long handle) => new(Process, handle, new WindowBounds(0, 0, 10, 10));

    private static (List<string> Names, TraversalBudget Budget, WalkHealth Health) Walk(
        Desktop desktop, params (Node Root, long Handle)[] windows)
    {
        List<string> names = new();
        TraversalBudget budget = new(TimeSpan.FromMinutes(1));
        WalkHealth health = new();
        UiaSceneDriver.Walk<Node, Node>(
            windows.Select(w => (w.Root, Window(w.Handle))).ToList(),
            static node => node.Children(),
            (node, _, _) =>
            {
                string first = SafeUiaProperties.Read(node.Name, string.Empty);
                string second = SafeUiaProperties.Read(node.Name, string.Empty);
                names.Add(first + second);
                return (true, node);
            },
            static () => false,
            budget,
            health,
            desktop.Probes);
        return (names, budget, health);
    }

    [Fact]
    public void Nothing_is_read_after_the_first_timeout_and_no_element_is_made_of_fallbacks()
    {
        int reads = 0;
        Node silent = new() { Name = () => { reads++; throw Timeout(); } };
        Node root = new() { Name = static () => "r", Children = () => [silent, silent] };

        (List<string> names, TraversalBudget budget, WalkHealth health) = Walk(new Desktop(), (root, 1));

        reads.Should().Be(1);
        names.Should().Equal("rr");
        health.Complete.Should().BeFalse();
        health.NotResponding!.WindowHandle.Should().Be(1);
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void Another_window_of_the_silent_thread_is_skipped_and_another_thread_is_still_read()
    {
        Desktop desktop = new();
        desktop.Threads[1] = 10;
        desktop.Threads[2] = 10;
        desktop.Threads[3] = 30;
        desktop.Silent.Add(1);
        Node silent = new() { Name = static () => throw Timeout() };
        Node sameThread = new() { Name = static () => "same" };
        Node otherThread = new() { Name = static () => "other" };

        (List<string> names, _, _) = Walk(desktop, (silent, 1), (sameThread, 2), (otherThread, 3));

        names.Should().Equal("otherother");
    }

    [Theory]
    [InlineData(typeof(PropertyNotSupportedException))]
    [InlineData(typeof(COMException))]
    public void An_ordinary_failure_stops_nothing(Type failure)
    {
        using UIA3Automation automation = new();
        Exception exception = failure == typeof(COMException)
            ? new COMException("unspecified", UnspecifiedFailure)
            : new PropertyNotSupportedException(PropertyId.Find(
                automation.AutomationType, automation.PropertyLibrary.Element.Name.Id));
        Node root = new() { Name = () => throw exception, Children = static () => [new Node()] };

        (List<string> names, _, WalkHealth health) = Walk(new Desktop(), (root, 1));

        names.Should().Equal(string.Empty, "nodenode");
        health.NotResponding.Should().BeNull();
    }

    [Fact]
    public void A_slow_read_from_a_window_that_answers_stops_nothing()
    {
        Desktop desktop = new();
        Node root = new()
        {
            Name = () => { desktop.Clock += WindowReadGuard.SlowReadMs; return "slow"; },
            Children = static () => [new Node()],
        };

        (List<string> names, TraversalBudget budget, _) = Walk(desktop, (root, 1));

        names.Should().Equal("slowslow", "nodenode");
        budget.IsTruncated.Should().BeFalse();
    }

    [Fact]
    public void A_slow_read_that_returns_from_a_silent_window_ends_its_walk()
    {
        Desktop desktop = new();
        desktop.Silent.Add(1);
        Node root = new() { Name = () => { desktop.Clock += WindowReadGuard.SlowReadMs; return "stale"; } };

        (List<string> names, _, WalkHealth health) = Walk(desktop, (root, 1));

        names.Should().BeEmpty();
        health.NotResponding.Should().NotBeNull();
    }

    [Fact]
    public void A_timeout_of_a_window_that_closed_is_an_ordinary_failed_read()
    {
        Desktop desktop = new();
        desktop.Closed.Add(1);
        Node root = new() { Name = static () => throw Timeout() };

        (List<string> names, _, WalkHealth health) = Walk(desktop, (root, 1));

        names.Should().Equal(string.Empty);
        health.NotResponding.Should().BeNull();
    }

    [Fact]
    public void A_slow_and_empty_list_of_children_leaves_the_walk_incomplete()
    {
        Desktop desktop = new();
        Node root = new() { Children = () => { desktop.Clock += WindowReadGuard.SlowReadMs; return []; } };

        (List<string> names, TraversalBudget budget, WalkHealth health) = Walk(desktop, (root, 1));

        names.Should().HaveCount(1);
        health.Complete.Should().BeFalse();
        health.NotResponding.Should().BeNull();
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void Outside_a_guard_a_timeout_still_gives_the_fallback()
    {
        string name = SafeUiaProperties.Read<string>(static () => throw Timeout(), "fallback");

        name.Should().Be("fallback");
    }

    [Fact]
    public void Closing_a_guard_brings_back_the_one_before_it()
    {
        using WindowReadGuard outer = new(1, Process, probes: new Desktop().Probes);

        new WindowReadGuard(2, Process, probes: new Desktop().Probes).Dispose();

        WindowReadGuard.Current.Should().BeSameAs(outer);
    }

    [Fact]
    public void The_refusal_of_a_silent_window_is_never_ignored_as_a_failed_read() =>
        SafeUiaProperties.IsIgnorableUiaException(new TargetNotRespondingException(1, Process, "x"))
            .Should().BeFalse();

    [Fact]
    public void A_locator_search_reads_a_silent_window_once()
    {
        int reads = 0;
        Node root = new() { Children = static () => [new Node(), new Node()] };
        NodeReads<Node> nodeReads = new(
            ControlType: static _ => ControlType.Button,
            WindowHandle: static _ => 0,
            AutomationId: _ => { reads++; throw Timeout(); },
            Name: static node => node.Name(),
            ClassName: static _ => string.Empty,
            Value: static _ => null,
            Children: static node => node.Children());
        TraversalBudget budget = new(TimeSpan.FromMinutes(1));
        WalkHealth health = new();
        List<Node> matches = new();

        UiaSceneDriver.Search(
            [(root, Window(1))], nodeReads, new ElementLocator(Name: "node"), static handle => handle,
            (node, _, _) => matches.Add(node), budget, health, new Desktop().Probes);

        reads.Should().Be(1);
        matches.Should().BeEmpty();
        health.NotResponding.Should().NotBeNull();
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void A_search_of_several_windows_reads_the_silent_one_once_and_keeps_the_other_thread()
    {
        using UIA3Automation automation = new();
        Desktop desktop = new();
        desktop.Threads[1] = 10;
        desktop.Threads[2] = 10;
        desktop.Threads[3] = 30;
        desktop.Silent.Add(1);
        FakeElement silent = new(automation) { Silent = true };
        FakeElement sameThread = new(automation);
        FakeElement otherThread = new(automation);
        WalkHealth health = new();

        List<ElementMatch> matches = ElementFinder.CollectMatches(
            [Root(silent, 1), Root(sameThread, 2), Root(otherThread, 3)],
            new ElementLocator(Name: "File"), health, desktop.Probes);

        silent.Reads.Should().Be(1);
        sameThread.Reads.Should().Be(0);
        matches.Should().ContainSingle().Which.WindowHandle.Should().Be(new IntPtr(3));
        health.Complete.Should().BeFalse();
    }

    [Fact]
    public void A_wait_for_absence_is_not_met_while_a_window_is_silent()
    {
        WalkHealth health = new();
        health.Drop(new TargetNotRespondingException(1, Process, "its content cannot be read"));

        ElementWaiter.PollResult poll = ElementWaiter.Judge(
            Process, new ElementLocator(Name: "File"), WaitCondition.NotExists,
            new ElementWaiter.WaitExpectation(null, null, null, null), [], ElementLookupStatus.None, health);

        poll.ConditionMet.Should().BeFalse();
        poll.Complete.Should().BeFalse();
        poll.Health.Should().Contain(TargetNotRespondingException.Code);
    }

    [Fact]
    public void The_state_of_a_silent_element_is_not_built()
    {
        using UIA3Automation automation = new();
        FakeElement fake = new(automation) { Silent = true };
        ElementMatch match = new(
            new AutomationElement(fake), new ElementCandidate(0, "id", "File", "Button", "class", "title"), 1);
        using WindowReadGuard guard = new(1, Process, probes: new Desktop().Probes);

        Action build = () => ElementStateReader.BuildState(match);

        build.Should().Throw<TargetNotRespondingException>();
        fake.Reads.Should().Be(1);
    }

    [Fact]
    public void A_match_on_the_silent_thread_is_answered_by_the_silent_window()
    {
        using UIA3Automation automation = new();
        Desktop desktop = TwoThreads();
        desktop.Silent.Add(1);

        ElementSearchResult result = Find(desktop, index: null, Match(automation, 1));

        result.Match.Should().BeNull();
        result.Error.Should().StartWith(TargetNotRespondingException.Code);
        result.Status.Should().Be(ElementLookupStatus.WindowNotFound);
        result.Complete.Should().BeFalse();
    }

    [Fact]
    public void The_only_match_of_a_window_that_answers_is_found_beside_a_silent_one()
    {
        using UIA3Automation automation = new();

        ElementSearchResult result = Find(TwoThreads(), index: null, Match(automation, 3));

        result.Match!.WindowHandle.Should().Be(new IntPtr(3));
        result.Complete.Should().BeFalse();
    }

    [Fact]
    public void A_match_of_a_window_that_answers_on_a_silent_thread_is_found()
    {
        using UIA3Automation automation = new();

        ElementSearchResult result = Find(TwoThreads(), index: null, Match(automation, 2));

        result.Match!.WindowHandle.Should().Be(new IntPtr(2));
        result.Complete.Should().BeFalse();
    }

    [Fact]
    public void A_wait_is_met_by_a_window_that_answers_on_a_silent_thread()
    {
        using UIA3Automation automation = new();
        Desktop desktop = TwoThreads();

        ElementWaiter.PollResult poll = Poll(
            desktop, SilentFirstThread(desktop), WaitCondition.Exists, null, Match(automation, 2));

        poll.ConditionMet.Should().BeTrue();
    }

    [Fact]
    public void An_index_is_refused_while_a_window_is_silent()
    {
        using UIA3Automation automation = new();

        ElementSearchResult result = Find(TwoThreads(), index: 1, Match(automation, 1), Match(automation, 3));

        result.Match.Should().BeNull();
        result.Error.Should().StartWith(TargetNotRespondingException.Code)
            .And.EndWith(ElementFinder.IndexWhileSilent);
        result.Complete.Should().BeFalse();
    }

    [Fact]
    public void A_wait_on_an_index_is_not_met_while_a_window_is_silent()
    {
        using UIA3Automation automation = new();
        Desktop desktop = TwoThreads();

        ElementWaiter.PollResult poll = Poll(
            desktop, SilentFirstThread(desktop), WaitCondition.Exists, 1, Match(automation, 1), Match(automation, 3));

        poll.ConditionMet.Should().BeFalse();
        poll.Health.Should().Contain(TargetNotRespondingException.Code)
            .And.EndWith(ElementFinder.IndexWhileSilent);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, true)]
    [InlineData(2, true)]
    public void A_lookup_without_a_readable_match_is_answered_by_the_silent_window(int? index, bool matched)
    {
        using UIA3Automation automation = new();
        ElementMatch[] matches = matched ? [Match(automation, 2), Match(automation, 3)] : [];

        ElementSearchResult result = Find(TwoThreads(), index, matches);

        result.Error.Should().StartWith(TargetNotRespondingException.Code);
        result.Complete.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(5)]
    public void A_wait_reads_nothing_from_a_window_known_to_be_silent(int? index)
    {
        using UIA3Automation automation = new();
        FakeElement fake = new(automation);
        Desktop desktop = TwoThreads();
        desktop.Silent.Add(2);

        ElementWaiter.PollResult poll = Poll(
            desktop, SilentFirstThread(desktop), WaitCondition.Exists, index, Match(fake, 2));

        poll.ConditionMet.Should().BeFalse();
        poll.Complete.Should().BeFalse();
        poll.Health.Should().Contain(TargetNotRespondingException.Code);
        fake.Reads.Should().Be(0);
    }

    [Fact]
    public void A_wait_watches_the_window_of_the_indexed_match()
    {
        using UIA3Automation automation = new();
        Desktop desktop = TwoThreads();
        WalkHealth health = new();
        FakeElement silent = new(automation) { Silent = true };

        ElementWaiter.PollResult poll = Poll(
            desktop, health, WaitCondition.Exists, 1, Match(automation, 1), Match(silent, 3));

        poll.ConditionMet.Should().BeFalse();
        health.NotResponding!.WindowHandle.Should().Be(3);
    }

    [Fact]
    public void A_wait_is_met_by_the_match_of_a_window_that_answers()
    {
        using UIA3Automation automation = new();
        Desktop desktop = TwoThreads();

        ElementWaiter.PollResult poll = Poll(
            desktop, SilentFirstThread(desktop), WaitCondition.Exists, null, Match(automation, 3));

        poll.ConditionMet.Should().BeTrue();
    }

    [Fact]
    public void Several_quick_reads_that_add_up_to_a_slow_one_do_not_stop_the_walk()
    {
        const int quickReadMs = 600;
        using UIA3Automation automation = new();
        Desktop desktop = new();
        desktop.Silent.Add(1);
        FakeElement slow = new(automation) { OnRead = () => desktop.Clock += quickReadMs };
        WalkHealth health = new();

        List<ElementMatch> matches = ElementFinder.CollectMatches(
            [Root(slow, 1)], new ElementLocator(Name: "File"), health, desktop.Probes);

        matches.Should().ContainSingle();
        health.NotResponding.Should().BeNull();
    }

    [Fact]
    public void Counting_quick_child_types_does_not_stop_a_wait()
    {
        const int quickReadMs = 600;
        using UIA3Automation automation = new();
        Desktop desktop = new();
        desktop.Silent.Add(1);
        Action quick = () => desktop.Clock += quickReadMs;
        AutomationElement child = new(new FakeElement(automation) { OnRead = quick });
        FakeElement parent = new(automation) { OnRead = quick, Nested = [child, child, child, child] };

        ElementWaiter.PollResult poll = Poll(
            desktop, new WalkHealth(), WaitCondition.ChildCount, null, Match(parent, 1));

        poll.ChildCount.Should().Be(4);
    }

    [Fact]
    public void The_pinned_state_of_a_silent_window_lets_the_silence_out()
    {
        using UIA3Automation automation = new();
        FakeElement fake = new(automation) { Silent = true };
        using WindowReadGuard guard = new(1, Process, probes: new Desktop().Probes);

        Action read = () => UiaSceneDriver.ReadState(new AutomationElement(fake), "1.2", "title", 1, guard);

        read.Should().Throw<TargetNotRespondingException>();
    }

    [Fact]
    public void The_pinned_state_of_a_window_that_answers_is_read()
    {
        using UIA3Automation automation = new();
        FakeElement fake = new(automation) { FakeRuntimeId = [1, 2] };
        using WindowReadGuard guard = new(1, Process, probes: new Desktop().Probes);

        ElementState? state = UiaSceneDriver.ReadState(new AutomationElement(fake), "1.2", "title", 1, guard);

        state!.Name.Should().Be("File");
        state.WindowTitle.Should().Be("title");
    }

    [Fact]
    public void Watched_events_say_that_other_windows_may_be_missing_after_a_silence()
    {
        UiEventWatchResult result = UiEventWatcher.Report(
            Process, 100, truncated: false, [], SilentFirstThread(TwoThreads()));

        result.Unwatched.Should().StartWith(TargetNotRespondingException.Code)
            .And.EndWith("Other windows of the process may not be watched either.");
    }

    [Fact]
    public void Watched_events_name_nothing_unwatched_when_every_window_answered() =>
        UiEventWatcher.Report(Process, 100, truncated: false, [], new WalkHealth()).Unwatched.Should().BeNull();

    [Theory]
    [InlineData(true, 2L)]
    [InlineData(false, 1L)]
    public void A_transient_overlay_is_not_moved_to_the_front_as_the_main_window(bool transient, long first)
    {
        List<(IntPtr Handle, string Title)> ordered = [(2, "app"), (1, "main")];

        NativeWindowEnumerator.MoveToFront(ordered, 1, window => transient && window == 1)[0].Handle.Should().Be(new IntPtr(first));
    }

    [Fact]
    public void A_transient_main_window_goes_before_a_transient_overlay()
    {
        List<(IntPtr Handle, string Title)> ordered = [(2, "menu"), (1, "main")];

        NativeWindowEnumerator.MoveToFront(ordered, 1, static _ => true)[0].Handle.Should().Be(new IntPtr(1));
    }

    [Fact]
    public void A_slow_successful_read_from_a_busy_window_keeps_its_value()
    {
        Desktop desktop = new();
        desktop.BusyMs[1] = BusyForMs;
        Node root = new() { Name = () => { desktop.Clock += WindowReadGuard.SlowReadMs; return "slow"; } };

        (List<string> names, _, WalkHealth health) = Walk(desktop, (root, 1));

        names.Should().Equal("slowslow");
        health.NotResponding.Should().BeNull();
    }

    [Fact]
    public void A_one_shot_lookup_waits_for_a_busy_window_on_a_silent_thread()
    {
        using UIA3Automation automation = new();
        Desktop desktop = TwoThreads();
        desktop.BusyMs[1] = BusyForMs;

        ElementSearchResult result = Find(desktop, index: null, Match(automation, 1));

        result.Match.Should().NotBeNull();
    }

    [Fact]
    public void A_polling_wait_asks_a_busy_window_on_a_silent_thread_only_briefly()
    {
        using UIA3Automation automation = new();
        Desktop desktop = TwoThreads();
        desktop.BusyMs[1] = BusyForMs;

        ElementWaiter.PollResult poll = Poll(
            desktop, SilentFirstThread(desktop), WaitCondition.Exists, null, Match(automation, 1));

        poll.ConditionMet.Should().BeFalse();
    }

    [Fact]
    public void A_timeout_inside_a_window_that_answers_keeps_the_other_windows_of_its_thread()
    {
        Node hungPart = new() { Name = static () => throw Timeout() };
        Node sameThread = new() { Name = static () => "same" };

        (List<string> names, TraversalBudget budget, _) = Walk(TwoThreads(), (hungPart, 1), (sameThread, 2));

        names.Should().Equal("samesame");
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void A_lookup_searches_the_thread_of_a_window_that_answers_after_a_timeout()
    {
        using UIA3Automation automation = new();
        FakeElement hungPart = new(automation) { Silent = true };

        List<ElementMatch> matches = ElementFinder.CollectMatches(
            [Root(hungPart, 1), Root(new FakeElement(automation), 2)],
            new ElementLocator(Name: "File"), new WalkHealth(), TwoThreads().Probes);

        matches.Should().ContainSingle().Which.WindowHandle.Should().Be(new IntPtr(2));
    }

    [Fact]
    public void A_capture_after_a_silence_is_stopped_and_not_only_short_of_branches()
    {
        TraversalBudget budget = new(TimeSpan.FromMinutes(1));
        budget.MarkTruncated(TraversalTruncationReasons.ComError);

        SceneCapture capture = UiaSceneDriver.Captured([], [], budget, SilentFirstThread(TwoThreads()));

        capture.Gaps.Should().Be(SceneGaps.FailedReads | SceneGaps.Stopped);
    }

    [Fact]
    public void Selecting_an_item_ends_at_the_first_silence()
    {
        using UIA3Automation automation = new();
        FakeElement silent = new(automation) { Silent = true };
        FakeElement container = new(automation)
        {
            Nested = [new AutomationElement(silent), new AutomationElement(silent)],
        };

        OperationResult result = Select(container, static _ => { });

        result.Error.Should().StartWith(TargetNotRespondingException.Code);
        silent.Reads.Should().Be(1);
    }

    [Fact]
    public void Selecting_in_a_virtualizing_list_ends_at_the_first_silence()
    {
        using UIA3Automation automation = new();
        FakeElement silent = new(automation) { Silent = true };
        FakeElement list = new(automation)
        {
            ControlTypeId = ListControlTypeId,
            Framework = "WPF",
            HoldsItems = true,
            Nested = [new AutomationElement(silent)],
        };

        OperationResult result = Select(list, static _ => { });

        result.Error.Should().StartWith(TargetNotRespondingException.Code);
    }

    [Fact]
    public void The_focus_and_the_selection_are_made_with_no_read_guard_open()
    {
        using UIA3Automation automation = new();
        List<WindowReadGuard?> open = [];
        FakeElement item = new(automation) { OnSelect = () => open.Add(WindowReadGuard.Current) };
        FakeElement container = new(automation) { Nested = [new AutomationElement(item)] };

        OperationResult result = Select(container, _ => open.Add(WindowReadGuard.Current));

        result.Success.Should().BeTrue();
        open.Should().HaveCount(2).And.OnlyContain(guard => guard == null);
    }

    [Fact]
    public void A_selection_that_was_made_is_not_undone_by_a_later_silent_read()
    {
        using UIA3Automation automation = new();
        bool selected = false;
        FakeElement item = new(automation) { OnSelect = () => selected = true };
        FakeElement container = new(automation)
        {
            Framework = "WPF",
            HoldsItems = true,
            Item = new AutomationElement(item),
            OnRead = () => { if (selected) throw Timeout(); },
        };

        OperationResult result = Select(container, static _ => { });

        selected.Should().BeTrue();
        result.Success.Should().BeTrue(result.Error);
    }

    [Fact]
    public void A_selection_in_a_combo_box_stands_when_closing_the_list_fails()
    {
        using UIA3Automation automation = new();
        bool selected = false;
        FakeElement item = new(automation) { OnSelect = () => selected = true };
        FakeElement combo = ClosingFails(automation, item, () => selected);

        OperationResult result = Select(combo, static _ => { });

        selected.Should().BeTrue();
        result.Success.Should().BeTrue(result.Error);
    }

    [Fact]
    public void A_selection_by_substring_in_a_combo_box_stands_when_closing_the_list_fails()
    {
        using UIA3Automation automation = new();
        bool selected = false;
        FakeElement item = new(automation) { OnSelect = () => selected = true };
        FakeElement combo = ClosingFails(automation, item, () => selected);

        OperationResult result = SelectBySubstring(combo);

        selected.Should().BeTrue();
        result.Success.Should().BeTrue(result.Error);
    }

    [Fact]
    public void A_selection_by_substring_stands_when_the_name_cannot_be_read_after_it()
    {
        using UIA3Automation automation = new();
        bool selected = false;
        FakeElement item = new(automation)
        {
            OnSelect = () => selected = true,
            OnRead = () => { if (selected) throw Timeout(); },
        };
        FakeElement tab = new(automation) { ControlTypeId = TabControlTypeId, Nested = [new AutomationElement(item)] };

        OperationResult result = SelectBySubstring(tab);

        result.Data.Should().Be(new SelectItemResult("File"));
    }

    [Fact]
    public void A_search_that_lost_a_slow_and_empty_branch_does_not_say_that_there_is_no_descendant()
    {
        using UIA3Automation automation = new();
        Desktop desktop = new();
        FakeElement container = new(automation) { OnFind = () => desktop.Clock += WindowReadGuard.SlowReadMs };

        OperationResult result = SelectWatched(desktop, container, "Other");

        result.Error.Should().Contain("could not be read in time").And.NotContain("No selectable descendant");
    }

    [Fact]
    public void A_list_search_that_lost_its_slow_and_empty_children_does_not_say_that_the_item_is_not_found()
    {
        using UIA3Automation automation = new();
        Desktop desktop = new();
        FakeElement list = new(automation)
        {
            ControlTypeId = ListControlTypeId,
            Framework = "WPF",
            HoldsItems = true,
            OnFind = () => desktop.Clock += WindowReadGuard.SlowReadMs,
        };

        OperationResult result = SelectWatched(desktop, list, "Other");

        result.Error.Should().Contain("could not be read in time").And.NotContain("not found");
    }

    [Fact]
    public void A_pass_over_all_items_that_missed_the_displayed_ones_does_not_say_that_the_item_is_not_found()
    {
        using UIA3Automation automation = new();
        Desktop desktop = new();
        FakeElement list = new(automation)
        {
            ControlTypeId = ListControlTypeId,
            Framework = "WPF",
            HoldsItems = true,
            Item = new AutomationElement(new FakeElement(automation)),
            OnFind = () => desktop.Clock += WindowReadGuard.SlowReadMs,
        };

        OperationResult result = SelectWatched(desktop, list, "Other");

        result.Error.Should().Contain("could not be read in time").And.NotContain("not found");
    }

    [Fact]
    public void A_list_search_ends_at_the_first_silent_text_of_an_item_that_the_list_returns()
    {
        using UIA3Automation automation = new();
        FakeElement silent = new(automation) { Silent = true };

        OperationResult result = Select(VirtualizingList(automation, silent, []), static _ => { });

        result.Error.Should().StartWith(TargetNotRespondingException.Code);
        silent.Reads.Should().Be(1);
    }

    [Fact]
    public void No_scroll_is_restored_after_a_search_that_a_silence_ended()
    {
        using UIA3Automation automation = new();
        List<double> scrolls = [];
        FakeElement silent = new(automation) { Silent = true };

        Select(VirtualizingList(automation, silent, scrolls), static _ => { });

        scrolls.Should().BeEmpty();
    }

    [Fact]
    public void A_realize_that_times_out_ends_the_search_as_a_silent_window()
    {
        using UIA3Automation automation = new();
        List<double> scrolls = [];
        FakeElement hidden = new(automation) { OnRealize = static () => throw Timeout() };

        OperationResult result = Select(VirtualizingList(automation, hidden, scrolls), static _ => { });

        result.Error.Should().StartWith(TargetNotRespondingException.Code);
        scrolls.Should().BeEmpty();
    }

    [Fact]
    public void The_scroll_is_restored_after_a_search_that_selected_nothing()
    {
        using UIA3Automation automation = new();
        List<double> scrolls = [];

        Select(VirtualizingList(automation, null, scrolls), static _ => { });

        scrolls.Should().ContainSingle();
    }

    [Fact]
    public void Events_are_refused_when_the_only_window_is_silent() =>
        UiEventWatcher.Refusal(Process, watchable: 0, SilentFirstThread(TwoThreads()))
            .Should().StartWith(TargetNotRespondingException.Code);

    [Fact]
    public void Events_are_watched_on_the_windows_that_answered() =>
        UiEventWatcher.Refusal(Process, watchable: 1, SilentFirstThread(TwoThreads())).Should().BeNull();

    /// <summary>Windows 1 and 2 share a thread; window 3 has its own.</summary>
    private static Desktop TwoThreads()
    {
        Desktop desktop = new();
        desktop.Threads[1] = 10;
        desktop.Threads[2] = 10;
        desktop.Threads[3] = 30;
        return desktop;
    }

    private static WalkHealth SilentFirstThread(Desktop desktop)
    {
        WalkHealth health = new();
        health.DropSilent(
            new TargetNotRespondingException(1, Process, "its content cannot be read"), desktop.Probes.ThreadOf(1));
        return health;
    }

    private static OperationResult Select(FakeElement container, Action<AutomationElement> focus) =>
        ActionInvoker.SelectPinnedItem(
            new AutomationElement(container), "File", focus,
            () => new WindowReadGuard(1, Process, probes: new Desktop().Probes));

    // Closing the list reads IsEnabled, which fails once the item is selected.
    private static FakeElement ClosingFails(AutomationBase automation, FakeElement item, Func<bool> selected) =>
        new(automation)
        {
            ControlTypeId = ComboBoxControlTypeId,
            Enabled = false,
            Nested = [new AutomationElement(item)],
            OnRead = () => { if (selected()) throw Timeout(); },
        };

    private static OperationResult SelectBySubstring(FakeElement container)
    {
        ItemNameMatcher.TryCreate(null, "Fil", null, out ItemNameMatcher? matcher, out _);
        return ActionInvoker.SelectIn(
            new AutomationElement(container), matcher!, static _ => { },
            () => ActionInvoker.SelectionGuard(1, Process, new Desktop().Probes));
    }

    private static OperationResult SelectWatched(Desktop desktop, FakeElement container, string itemName) =>
        ActionInvoker.SelectPinnedItem(
            new AutomationElement(container), itemName, static _ => { },
            () => ActionInvoker.SelectionGuard(1, Process, desktop.Probes));

    private static FakeElement VirtualizingList(AutomationBase automation, FakeElement? item, List<double> scrolls) =>
        new(automation)
        {
            ControlTypeId = ListControlTypeId,
            Framework = "WPF",
            HoldsItems = true,
            Item = item is null ? null : new AutomationElement(item),
            Scrolls = scrolls,
        };

    private static ElementMatch Match(AutomationBase automation, long handle) =>
        Match(new FakeElement(automation), handle);

    private static ElementMatch Match(FakeElement element, long handle) => new(
        new AutomationElement(element),
        new ElementCandidate(0, "id", "File", "Button", "class", "title"),
        new IntPtr(handle));

    private static ElementSearchResult Find(Desktop desktop, int? index, params ElementMatch[] matches)
    {
        using UIA3Automation automation = new();
        return ElementFinder.Conclude(
            Process, new ElementLocator(Name: "File", Index: index), null,
            [Root(new FakeElement(automation), 3)], [.. matches], SilentFirstThread(desktop), desktop.Probes);
    }

    private static ElementWaiter.PollResult Poll(
        Desktop desktop, WalkHealth health, WaitCondition condition, int? index, params ElementMatch[] matches) =>
        ElementWaiter.Conclude(
            Process, new ElementLocator(Name: "File", Index: index), condition,
            new ElementWaiter.WaitExpectation(null, null, 4, null), [.. matches],
            ElementProbe.Classify(1, matches.Length, index), health, desktop.Probes);

    private static WindowRoot Root(FakeElement element, long handle) =>
        new(new AutomationElement(element), new IntPtr(handle), "window", Process);

    /// <summary>A button named File whose reads are counted, and time out when it is silent.</summary>
    private sealed class FakeElement(AutomationBase automation) : FrameworkAutomationElementBase(automation)
    {
        public bool Silent { get; init; }

        public int Reads { get; private set; }

        public Action OnRead { get; init; } = static () => { };

        public AutomationElement[] Nested { get; init; } = [];

        public int[]? FakeRuntimeId { get; init; }

        public int ControlTypeId { get; init; } = 50000;

        public string? Framework { get; init; }

        public bool HoldsItems { get; init; }

        public bool? Enabled { get; init; }

        /// <summary>The one item the ItemContainer pattern returns.</summary>
        public AutomationElement? Item { get; init; }

        /// <summary>Set for an element that can scroll; receives the vertical percentage of each call.</summary>
        public List<double>? Scrolls { get; init; }

        public Action OnFind { get; init; } = static () => { };

        /// <summary>Set for an item that its container has not displayed yet.</summary>
        public Action? OnRealize { get; init; }

        /// <summary>Set for an element that can be selected.</summary>
        public Action? OnSelect { get; init; }

        protected override object InternalGetPropertyValue(int propertyId, bool cached, bool useDefaultIfNotSupported)
        {
            Reads++;
            OnRead();
            if (Silent) throw Timeout();
            if (FakeRuntimeId is not null && propertyId == Automation.PropertyLibrary.Element.RuntimeId.Id) return FakeRuntimeId;
            if (propertyId == Automation.PropertyLibrary.Element.Name.Id) return "File";
            if (propertyId == Automation.PropertyLibrary.Element.ControlType.Id) return ControlTypeId;
            if (Enabled is { } enabled && propertyId == Automation.PropertyLibrary.Element.IsEnabled.Id) return enabled;
            if (Framework is not null && propertyId == Automation.PropertyLibrary.Element.FrameworkId.Id) return Framework;
            return Automation.NotSupportedValue;
        }

        protected override object InternalGetPattern(int patternId, bool cached) =>
            throw new PatternNotSupportedException(PatternId.Find(Automation.AutomationType, patternId));

        public override void SetFocus()
        {
        }

        public override AutomationElement[] FindAll(TreeScope treeScope, ConditionBase condition)
        {
            OnFind();
            return Nested;
        }

        protected override IAutomationPattern<IExpandCollapsePattern> InitializeExpandCollapsePattern() =>
            Unsupported<IExpandCollapsePattern>();

        public override AutomationElement? FindFirst(TreeScope treeScope, ConditionBase condition) => null;

        public override AutomationElement[] FindAllWithOptions(
            TreeScope treeScope,
            ConditionBase condition,
            TreeTraversalOptions traversalOptions,
            AutomationElement root) => [];

        public override AutomationElement? FindFirstWithOptions(
            TreeScope treeScope,
            ConditionBase condition,
            TreeTraversalOptions traversalOptions,
            AutomationElement root) => null;

        public override AutomationElement? FindAt(TreeScope treeScope, int index, ConditionBase condition) => null;

        public override bool TryGetClickablePoint(out Point point)
        {
            point = Point.Empty;
            return false;
        }

        public override ActiveTextPositionChangedEventHandlerBase RegisterActiveTextPositionChangedEvent(
            TreeScope treeScope,
            Action<AutomationElement, ITextRange> action) => throw new System.NotSupportedException();

        public override AutomationEventHandlerBase RegisterAutomationEvent(
            EventId @event,
            TreeScope treeScope,
            Action<AutomationElement, EventId> action) => throw new System.NotSupportedException();

        public override PropertyChangedEventHandlerBase RegisterPropertyChangedEvent(
            TreeScope treeScope,
            Action<AutomationElement, PropertyId, object> action,
            PropertyId[] properties) => throw new System.NotSupportedException();

        public override StructureChangedEventHandlerBase RegisterStructureChangedEvent(
            TreeScope treeScope,
            Action<AutomationElement, StructureChangeType, int[]> action) => throw new System.NotSupportedException();

        public override NotificationEventHandlerBase RegisterNotificationEvent(
            TreeScope treeScope,
            Action<AutomationElement, NotificationKind, NotificationProcessing, string, string> action) =>
            throw new System.NotSupportedException();

        public override TextEditTextChangedEventHandlerBase RegisterTextEditTextChangedEventHandler(
            TreeScope treeScope,
            TextEditChangeType textEditChangeType,
            Action<AutomationElement, TextEditChangeType, string[]> action) => throw new System.NotSupportedException();

        public override PatternId[] GetSupportedPatterns() => [];

        public override PropertyId[] GetSupportedProperties() => [];

        public override AutomationElement? GetUpdatedCache() => null;

        public override AutomationElement[] GetCachedChildren() => [];

        public override AutomationElement GetCachedParent() => null!;

        public override int GetHashCode() => 0;

        public override object GetCurrentMetadataValue(PropertyId targetId, int metadataId) => Automation.NotSupportedValue;

        public override void UnregisterActiveTextPositionChangedEventHandler(ActiveTextPositionChangedEventHandlerBase eventHandler) { }
        public override void UnregisterAutomationEventHandler(AutomationEventHandlerBase eventHandler) { }
        public override void UnregisterPropertyChangedEventHandler(PropertyChangedEventHandlerBase eventHandler) { }
        public override void UnregisterStructureChangedEventHandler(StructureChangedEventHandlerBase eventHandler) { }
        public override void UnregisterNotificationEventHandler(NotificationEventHandlerBase eventHandler) { }
        public override void UnregisterTextEditTextChangedEventHandler(TextEditTextChangedEventHandlerBase eventHandler) { }

        private UnsupportedAutomationPattern<T> Unsupported<T>() where T : IPattern => new(Automation.PatternLibrary.InvokePattern);

        protected override IAutomationPattern<IAnnotationPattern> InitializeAnnotationPattern() => Unsupported<IAnnotationPattern>();
        protected override IAutomationPattern<IDockPattern> InitializeDockPattern() => Unsupported<IDockPattern>();
        protected override IAutomationPattern<IDragPattern> InitializeDragPattern() => Unsupported<IDragPattern>();
        protected override IAutomationPattern<IDropTargetPattern> InitializeDropTargetPattern() => Unsupported<IDropTargetPattern>();
        protected override IAutomationPattern<IGridItemPattern> InitializeGridItemPattern() => Unsupported<IGridItemPattern>();
        protected override IAutomationPattern<IGridPattern> InitializeGridPattern() => Unsupported<IGridPattern>();
        protected override IAutomationPattern<IInvokePattern> InitializeInvokePattern() => Unsupported<IInvokePattern>();
        protected override IAutomationPattern<IItemContainerPattern> InitializeItemContainerPattern() => HoldsItems
            ? new SupportedPattern<IItemContainerPattern>(new Items(Item))
            : Unsupported<IItemContainerPattern>();
        protected override IAutomationPattern<ILegacyIAccessiblePattern> InitializeLegacyIAccessiblePattern() => Unsupported<ILegacyIAccessiblePattern>();
        protected override IAutomationPattern<IMultipleViewPattern> InitializeMultipleViewPattern() => Unsupported<IMultipleViewPattern>();
        protected override IAutomationPattern<IObjectModelPattern> InitializeObjectModelPattern() => Unsupported<IObjectModelPattern>();
        protected override IAutomationPattern<IRangeValuePattern> InitializeRangeValuePattern() => Unsupported<IRangeValuePattern>();
        protected override IAutomationPattern<IScrollItemPattern> InitializeScrollItemPattern() => Unsupported<IScrollItemPattern>();
        protected override IAutomationPattern<IScrollPattern> InitializeScrollPattern() => Scrolls is { } scrolls
            ? new SupportedPattern<IScrollPattern>(new Scrollable(this, scrolls))
            : Unsupported<IScrollPattern>();
        protected override IAutomationPattern<ISelection2Pattern> InitializeSelection2Pattern() => Unsupported<ISelection2Pattern>();
        protected override IAutomationPattern<ISelectionItemPattern> InitializeSelectionItemPattern() => OnSelect is { } select
            ? new SupportedPattern<ISelectionItemPattern>(new Selectable(select))
            : Unsupported<ISelectionItemPattern>();
        protected override IAutomationPattern<ISelectionPattern> InitializeSelectionPattern() => Unsupported<ISelectionPattern>();
        protected override IAutomationPattern<ISpreadsheetItemPattern> InitializeSpreadsheetItemPattern() => Unsupported<ISpreadsheetItemPattern>();
        protected override IAutomationPattern<ISpreadsheetPattern> InitializeSpreadsheetPattern() => Unsupported<ISpreadsheetPattern>();
        protected override IAutomationPattern<IStylesPattern> InitializeStylesPattern() => Unsupported<IStylesPattern>();
        protected override IAutomationPattern<ISynchronizedInputPattern> InitializeSynchronizedInputPattern() => Unsupported<ISynchronizedInputPattern>();
        protected override IAutomationPattern<ITableItemPattern> InitializeTableItemPattern() => Unsupported<ITableItemPattern>();
        protected override IAutomationPattern<ITablePattern> InitializeTablePattern() => Unsupported<ITablePattern>();
        protected override IAutomationPattern<IText2Pattern> InitializeText2Pattern() => Unsupported<IText2Pattern>();
        protected override IAutomationPattern<ITextChildPattern> InitializeTextChildPattern() => Unsupported<ITextChildPattern>();
        protected override IAutomationPattern<ITextEditPattern> InitializeTextEditPattern() => Unsupported<ITextEditPattern>();
        protected override IAutomationPattern<ITextPattern> InitializeTextPattern() => Unsupported<ITextPattern>();
        protected override IAutomationPattern<ITogglePattern> InitializeTogglePattern() => Unsupported<ITogglePattern>();
        protected override IAutomationPattern<ITransform2Pattern> InitializeTransform2Pattern() => Unsupported<ITransform2Pattern>();
        protected override IAutomationPattern<ITransformPattern> InitializeTransformPattern() => Unsupported<ITransformPattern>();
        protected override IAutomationPattern<IValuePattern> InitializeValuePattern() => Unsupported<IValuePattern>();
        protected override IAutomationPattern<IVirtualizedItemPattern> InitializeVirtualizedItemPattern() => OnRealize is { } realize
            ? new SupportedPattern<IVirtualizedItemPattern>(new Hidden(realize))
            : Unsupported<IVirtualizedItemPattern>();
        protected override IAutomationPattern<IWindowPattern> InitializeWindowPattern() => Unsupported<IWindowPattern>();

        private sealed class SupportedPattern<T>(T pattern) : IAutomationPattern<T> where T : IPattern
        {
            public bool IsSupported => true;
            public T Pattern => pattern;
            public T PatternOrDefault => pattern;
            public bool TryGetPattern(out T found)
            {
                found = pattern;
                return true;
            }
        }

        private sealed class Items(AutomationElement? item) : IItemContainerPattern
        {
            public AutomationElement FindItemByProperty(AutomationElement? startAfter, PropertyId? property, object? value) =>
                startAfter is null ? item! : null!;
        }

        private sealed class Scrollable(FrameworkAutomationElementBase element, List<double> scrolls) : IScrollPattern
        {
            public IScrollPatternPropertyIds PropertyIds => null!;
            public AutomationProperty<double> HorizontalScrollPercent => Percent(element.Automation.PropertyLibrary.Scroll.HorizontalScrollPercent);
            public AutomationProperty<double> VerticalScrollPercent => Percent(element.Automation.PropertyLibrary.Scroll.VerticalScrollPercent);
            public AutomationProperty<double> HorizontalViewSize => null!;
            public AutomationProperty<double> VerticalViewSize => null!;
            public AutomationProperty<bool> HorizontallyScrollable => null!;
            public AutomationProperty<bool> VerticallyScrollable => null!;
            public void Scroll(ScrollAmount horizontalAmount, ScrollAmount verticalAmount) { }
            public void SetScrollPercent(double horizontalPercent, double verticalPercent) => scrolls.Add(verticalPercent);

            private AutomationProperty<double> Percent(PropertyId id) => new(id, element);
        }

        private sealed class Hidden(Action realize) : IVirtualizedItemPattern
        {
            public void Realize() => realize();
        }

        private sealed class Selectable(Action select) : ISelectionItemPattern
        {
            public ISelectionItemPatternEventIds EventIds => null!;
            public ISelectionItemPatternPropertyIds PropertyIds => null!;
            public AutomationProperty<bool> IsSelected => null!;
            public AutomationProperty<AutomationElement> SelectionContainer => null!;
            public void AddToSelection() { }
            public void RemoveFromSelection() { }
            public void Select() => select();
        }

#nullable disable
        private sealed class UnsupportedAutomationPattern<T>(PatternId patternId) : IAutomationPattern<T> where T : IPattern
        {
            public bool IsSupported => false;
            public T Pattern => throw new PatternNotSupportedException(patternId);
            public T PatternOrDefault => default;
            public bool TryGetPattern(out T pattern)
            {
                pattern = default;
                return false;
            }
        }

#nullable restore
    }
}
