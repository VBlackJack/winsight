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

namespace Winsight.Core.Tests;

/// <summary>The yield decision after a wait made with an injection window open.</summary>
public sealed class UserActivityAfterWaitTests
{
    private const int YieldMs = 3000;
    private const uint StartTick = 100_000;
    private const int JigglerPeriodMs = 2400;
    private const int LearningMoves = 5;

    [Fact]
    public void Input_that_arrived_during_the_wait_is_a_person_and_is_remembered()
    {
        (UserActivityTests.FakeUserActivityBackend clock, UserActivityMonitor monitor) = Desktop(filter: false);
        clock.Sleep(10_000);
        uint before = OpenWindow(clock);
        clock.Sleep(900);
        clock.RecordExternalInput();
        uint input = clock.TickNow();
        clock.Sleep(100);

        Refusal(monitor, before)!.HumanIdleMs.Should().Be(100);
        clock.Ledger.HumanTick.Should().Be(input);
    }

    [Fact]
    public void Without_new_input_the_session_record_decides()
    {
        (UserActivityTests.FakeUserActivityBackend clock, UserActivityMonitor monitor) = Desktop(filter: false);
        clock.RecordHuman(clock.TickNow());
        clock.Sleep(10);
        uint before = OpenWindow(clock);

        Refusal(monitor, before)!.HumanIdleMs.Should().Be(10);
        clock.Sleep(YieldMs);
        Refusal(monitor, before).Should().BeNull();
    }

    [Fact]
    public void With_the_policy_off_nothing_is_read_or_recorded()
    {
        YieldRefusal? refusal = UserActivityPolicy.EvaluateYield(
            null, () => throw new InvalidOperationException("read"), yieldOverridden: false);

        refusal.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_jiggler_move_during_the_wait_is_not_a_person(bool samplerTicked)
    {
        (UserActivityTests.FakeUserActivityBackend clock, UserActivityMonitor monitor) = LearnedJiggler(filter: true);
        uint? recorded = clock.Ledger.HumanTick;
        uint before = OpenWindow(clock);
        Jiggle(clock, LearningMoves + 1);
        if (samplerTicked)
        {
            monitor.SampleTick();
        }

        Refusal(monitor, before).Should().BeNull();
        Refusal(monitor, before).Should().BeNull("the same tick must be judged the same way twice");
        clock.Ledger.HumanTick.Should().Be(recorded);

        clock.MarkInjectionEnd();
        Jiggle(clock, LearningMoves + 2);
        monitor.Read().LastInputSource.Should().Be(UserActivityMonitor.SourcePeriodicMicroMove);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_same_move_with_the_filter_off_is_a_person(bool samplerTicked)
    {
        (UserActivityTests.FakeUserActivityBackend clock, UserActivityMonitor monitor) = LearnedJiggler(filter: false);
        uint before = OpenWindow(clock);
        Jiggle(clock, LearningMoves + 1);
        if (samplerTicked)
        {
            monitor.SampleTick();
        }

        Refusal(monitor, before).Should().NotBeNull();
        clock.Ledger.HumanTick.Should().Be(clock.TickNow());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_large_move_during_the_wait_is_a_person(bool samplerTicked)
    {
        (UserActivityTests.FakeUserActivityBackend clock, UserActivityMonitor monitor) = LearnedJiggler(filter: true);
        uint before = OpenWindow(clock);
        clock.Sleep(JigglerPeriodMs);
        clock.Cursor = new CursorPoint(800, 500);
        clock.RecordExternalInput();
        if (samplerTicked)
        {
            monitor.SampleTick();
        }

        Refusal(monitor, before).Should().NotBeNull();
        clock.Ledger.HumanTick.Should().Be(clock.TickNow());
    }

    [Fact]
    public void A_key_during_the_wait_is_a_person()
    {
        (UserActivityTests.FakeUserActivityBackend clock, UserActivityMonitor monitor) = LearnedJiggler(filter: true);
        uint before = OpenWindow(clock);
        clock.Sleep(JigglerPeriodMs);
        clock.RecordExternalInput();
        clock.HookState = Hooked(clock.TickNow(), UserActivityMonitor.KindKeyboard, injected: false);
        monitor.SampleTick();

        Refusal(monitor, before).Should().NotBeNull();
    }

    [Fact]
    public void Input_injected_by_another_program_during_the_wait_is_not_a_person()
    {
        (UserActivityTests.FakeUserActivityBackend clock, UserActivityMonitor monitor) = Desktop(filter: false);
        clock.Sleep(10_000);
        uint before = OpenWindow(clock);
        clock.Sleep(900);
        clock.RecordExternalInput();
        clock.HookState = Hooked(clock.TickNow(), UserActivityMonitor.KindKeyboard, injected: true);

        Refusal(monitor, before).Should().BeNull();
        clock.Ledger.HasHuman.Should().BeFalse();
    }

    private static HookInputState Hooked(uint tick, string kind, bool injected) => new(
        Active: true, HasEvent: true, LastEventTick: tick, LastInputKind: kind, LastEventInjected: injected,
        HasHardwareEvent: false, LastHardwareTick: 0, LastHardwareKind: kind, LastMouseWasMoveOnly: false);

    private static (UserActivityTests.FakeUserActivityBackend, UserActivityMonitor) Desktop(bool filter)
    {
        UserActivityTests.FakeUserActivityBackend clock = new(StartTick, StartTick)
        {
            Cursor = new CursorPoint(500, 500),
        };
        return (clock, new UserActivityMonitor(clock, () => new PeriodicMicroMoveConfig(Enabled: filter)));
    }

    private static (UserActivityTests.FakeUserActivityBackend, UserActivityMonitor) LearnedJiggler(bool filter)
    {
        (UserActivityTests.FakeUserActivityBackend clock, UserActivityMonitor monitor) = Desktop(filter);
        monitor.Read();
        for (int move = 1; move <= LearningMoves; move++)
        {
            Jiggle(clock, move);
            monitor.Read();
        }
        return (clock, monitor);
    }

    // A two-pixel move to and fro, once a period.
    private static void Jiggle(UserActivityTests.FakeUserActivityBackend clock, int move)
    {
        clock.Sleep(JigglerPeriodMs);
        clock.Cursor = new CursorPoint(500 + (move % 2 == 0 ? 0 : 2), 500);
        clock.RecordExternalInput();
    }

    private static uint OpenWindow(UserActivityTests.FakeUserActivityBackend clock)
    {
        uint before = clock.LastInputTick(clock.TickNow());
        clock.MarkInjectionStart(clock.TickNow(), null);
        return before;
    }

    private static YieldRefusal? Refusal(UserActivityMonitor monitor, uint inputTickBeforeWait) =>
        UserActivityPolicy.EvaluateYield(
            YieldMs, () => monitor.HumanIdleMsAfterWait(inputTickBeforeWait), yieldOverridden: false);
}
