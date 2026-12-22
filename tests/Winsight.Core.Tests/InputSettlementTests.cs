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

using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UserActivity;
using Xunit;
using FakeBackend = Winsight.Core.Tests.UserActivityTests.FakeUserActivityBackend;

namespace Winsight.Core.Tests;

/// <summary>
/// A later lease must still recognise Winsight's own last input, without ever
/// claiming input a person made. Every scenario runs on a fake clock and ledger.
/// </summary>
public sealed class InputSettlementTests
{
    private const uint Start = 1_000_000;
    private const uint PersonTick = Start - 60_000;
    private const int DispatchMs = 5;
    private const int GapMs = 1_000;
    private const int LongHoldMs = 10_000;

    private static (FakeBackend Clock, UserActivityMonitor Monitor) Desktop()
    {
        FakeBackend clock = new(startTick: Start, lastInputTick: PersonTick);
        return (clock, new UserActivityMonitor(clock));
    }

    private static void BeginLease(UserActivityMonitor monitor) =>
        monitor.BeginInjection(_ => null).Should().BeNull();

    private static void Dispatch(FakeBackend clock) =>
        SyntheticInput.Send(
            () =>
            {
                clock.Sleep(DispatchMs);
                clock.RecordExternalInput();
            },
            clock.TickNow,
            clock.RecordDispatch);

    private static void Person(FakeBackend clock) => clock.RecordExternalInput();

    private static void Lease(FakeBackend clock, UserActivityMonitor monitor, bool inject = true)
    {
        BeginLease(monitor);
        if (inject)
        {
            Dispatch(clock);
        }
        clock.MarkInjectionEnd();
    }

    private static void ShouldBeWinsight(UserActivityMonitor monitor, FakeBackend clock)
    {
        UserActivitySnapshot snapshot = monitor.Read();
        snapshot.LastInputSource.Should().Be(UserActivityMonitor.SourceWinsight);
        clock.Ledger.HumanTick.Should().Be(PersonTick);
    }

    private static void ShouldBeHuman(UserActivityMonitor monitor, FakeBackend clock, uint tick)
    {
        UserActivitySnapshot snapshot = monitor.Read();
        snapshot.LastInputSource.Should().Be(UserActivityMonitor.SourceHuman);
        clock.Ledger.HumanTick.Should().Be(tick);
    }

    [Fact]
    public void Own_input_stays_winsight_after_the_next_lease_starts()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        Lease(clock, monitor);
        clock.Sleep(GapMs);

        BeginLease(monitor);
        clock.Sleep(UserActivityPolicy.DefaultActivitySampleMs);

        ShouldBeWinsight(monitor, clock);
    }

    [Fact]
    public void A_lease_that_injected_nothing_does_not_turn_own_input_human()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        Lease(clock, monitor);
        clock.Sleep(GapMs);
        Lease(clock, monitor, inject: false);
        clock.Sleep(GapMs);
        Lease(clock, monitor, inject: false);
        clock.Sleep(GapMs);

        BeginLease(monitor);

        ShouldBeWinsight(monitor, clock);
    }

    [Fact]
    public void The_background_sampler_reports_own_input_as_winsight_after_the_next_lease_starts()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        Lease(clock, monitor);
        clock.Sleep(GapMs);
        BeginLease(monitor);
        clock.Sleep(UserActivityPolicy.DefaultActivitySampleMs);

        monitor.SampleTick();

        clock.Ledger.HumanTick.Should().Be(PersonTick);
    }

    [Fact]
    public void Input_by_a_person_before_the_first_lease_stays_human()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        Lease(clock, monitor, inject: false);
        clock.Sleep(GapMs);
        BeginLease(monitor);

        ShouldBeHuman(monitor, clock, PersonTick);
    }

    [Fact]
    public void Input_by_a_person_between_two_leases_stays_human()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        Lease(clock, monitor);
        clock.Sleep(GapMs);
        Person(clock);
        uint person = clock.TickNow();
        clock.Sleep(GapMs);

        BeginLease(monitor);

        ShouldBeHuman(monitor, clock, person);
    }

    [Fact]
    public void Input_by_a_person_in_a_tail_without_dispatch_resurfaces_as_human_after_the_next_lease_starts()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        BeginLease(monitor);
        Dispatch(clock);
        clock.Sleep(LongHoldMs);
        Person(clock);
        uint person = clock.TickNow();
        clock.Sleep(GapMs);
        clock.MarkInjectionEnd();
        clock.Sleep(GapMs);

        BeginLease(monitor);

        ShouldBeHuman(monitor, clock, person);
    }

    [Fact]
    public void With_the_hook_active_own_input_stays_winsight_after_the_next_lease_starts()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        clock.HookState = Hardware(PersonTick);
        Lease(clock, monitor);
        clock.HookState = clock.HookState with
        {
            LastEventTick = clock.TickNow(),
            LastEventInjected = true,
        };
        clock.Sleep(GapMs);
        BeginLease(monitor);

        ShouldBeWinsight(monitor, clock);
    }

    [Fact]
    public void With_the_hook_active_hardware_input_next_to_a_dispatch_is_never_settled()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        BeginLease(monitor);
        Dispatch(clock);
        clock.Sleep(DispatchMs);
        Person(clock);
        uint person = clock.TickNow();
        clock.HookState = Hardware(person);
        clock.MarkInjectionEnd();
        clock.Sleep(GapMs);

        BeginLease(monitor);

        clock.Ledger.HasSettled.Should().BeFalse();
        ShouldBeHuman(monitor, clock, person);
    }

    [Fact]
    public void A_refused_lease_leaves_the_ledger_untouched()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        Lease(clock, monitor);
        LedgerState before = clock.Ledger;
        clock.Sleep(GapMs);

        monitor.BeginInjection(_ => "refused").Should().Be("refused");

        clock.Ledger.Should().Be(before);
    }

    [Fact]
    public void An_older_version_that_never_sets_the_new_slots_still_leaves_a_person_human()
    {
        (FakeBackend clock, UserActivityMonitor monitor) = Desktop();
        Lease(clock, monitor);
        clock.Sleep(GapMs);
        BeginLease(monitor);
        clock.MarkInjectionEnd();
        clock.Sleep(GapMs);

        // The older writer moves only the window; the settled tick of the newer one stays behind.
        clock.RecordWinsightInjection(clock.TickNow() - DispatchMs, clock.TickNow());
        ShouldBeWinsight(monitor, clock);
        clock.Sleep(GapMs);
        Person(clock);

        ShouldBeHuman(monitor, clock, clock.TickNow());
    }

    [Fact]
    public void Only_input_beside_the_latest_dispatch_is_settled()
    {
        LedgerState ledger = Dispatched(start: Start - 200, end: Start - 100);
        const uint margin = InputAttributor.InjectionMarginMs;

        Settle(Start - 200 - margin, ledger).Should().Be(Start - 200 - margin);
        Settle(Start - 100 + margin, ledger).Should().Be(Start - 100 + margin);
        Settle(Start - 200 - margin - 1, ledger).Should().BeNull();
        Settle(Start - 100 + margin + 1, ledger).Should().BeNull();
        InputAttributor.SettledTick(Start - 150, lastInputIsWinsight: false, ledger, default).Should().BeNull();
        Settle(Start - 150, ledger with { HasDispatch = false }).Should().BeNull();
    }

    [Fact]
    public void Settlement_survives_the_tick_counter_wrap()
    {
        LedgerState ledger = Dispatched(start: unchecked(0u - 20), end: 20);

        Settle(5, ledger).Should().Be(5u);
        Settle(unchecked(0u - 30), ledger).Should().Be(unchecked(0u - 30));
    }

    [Fact]
    public void A_settled_tick_is_kept_and_matched_exactly()
    {
        LedgerState ledger = Dispatched(start: Start - 200, end: Start - 100) with
        {
            HasSettled = true,
            SettledTick = Start - 9_000,
            InjectionStartTick = Start - 50,
        };

        Settle(Start - 9_000, ledger).Should().Be(Start - 9_000);
        InputAttributor.Attribute(Start, Start - 9_000, ledger).LastInputIsWinsight.Should().BeTrue();
        InputAttributor.Attribute(Start, Start - 8_999, ledger).LastInputIsWinsight.Should().BeFalse();
    }

    [Fact]
    public void A_tick_slightly_in_the_future_has_age_zero()
    {
        InputAttributor.AgeMs(Start, Start + 10).Should().Be(0);
        InputAttributor.AgeMs(Start, Start + InputAttributor.FutureToleranceMs).Should().Be(0);
        InputAttributor.AgeMs(Start, Start + InputAttributor.FutureToleranceMs + 1)
            .Should().BeGreaterThan(InputAttributor.StaleInjectionMs);
        InputAttributor.AgeMs(5, unchecked(0u - 5)).Should().Be(10);
    }

    [Fact]
    public void Own_input_stamped_after_now_was_read_is_winsight()
    {
        LedgerState active = new(true, true, Start - 300, 0, false, 0);
        LedgerState ended = new(true, false, Start - 300, Start + 10, false, 0);

        InputAttributor.Attribute(Start, Start + 10, active).LastInputIsWinsight.Should().BeTrue();
        InputAttributor.Attribute(Start, Start - 1, ended).LastInputIsWinsight.Should().BeTrue();
    }

    [Fact]
    public void Human_input_stamped_after_now_was_read_counts_as_just_now()
    {
        FakeBackend clock = new(startTick: Start, lastInputTick: Start + 10);
        UserActivityMonitor monitor = new(clock);

        monitor.Read().HumanIdleMs.Should().Be(0);
    }

    [Fact]
    public void A_long_lease_keeps_its_own_input_while_it_still_dispatches()
    {
        LedgerState ledger = new(true, true, Start - 90_000, 0, false, 0, true, Start - 110, Start - 100);

        InputAttributor.Attribute(Start, Start - 100, ledger).LastInputIsWinsight.Should().BeTrue();
    }

    [Fact]
    public void A_crashed_holder_goes_stale_after_its_last_dispatch()
    {
        uint lastDispatch = Start - InputAttributor.StaleInjectionMs - 1_000;
        LedgerState ledger = new(
            true, true, Start - 90_000, 0, false, 0, true, lastDispatch - DispatchMs, lastDispatch);

        InputAttributor.Attribute(Start, Start - 10, ledger).LastInputIsWinsight.Should().BeFalse();
    }

    [Fact]
    public void A_dispatch_older_than_the_window_does_not_keep_it_alive()
    {
        // An older version opened this window and crashed; the dispatch slots are someone else's.
        uint start = Start - InputAttributor.StaleInjectionMs - 1_000;
        LedgerState ledger = new(true, true, start, 0, false, 0, true, start - 2_000, start - 1_000);

        InputAttributor.Attribute(Start, Start - 10, ledger).LastInputIsWinsight.Should().BeFalse();
    }

    private static LedgerState Dispatched(uint start, uint end) =>
        new(true, false, start, end, false, 0, true, start, end);

    private static uint? Settle(uint lastInput, LedgerState ledger) =>
        InputAttributor.SettledTick(lastInput, lastInputIsWinsight: true, ledger, default);

    private static HookInputState Hardware(uint tick) => new(
        Active: true,
        HasEvent: true,
        LastEventTick: tick,
        LastInputKind: UserActivityMonitor.KindKeyboard,
        LastEventInjected: false,
        HasHardwareEvent: true,
        LastHardwareTick: tick,
        LastHardwareKind: UserActivityMonitor.KindKeyboard);
}
