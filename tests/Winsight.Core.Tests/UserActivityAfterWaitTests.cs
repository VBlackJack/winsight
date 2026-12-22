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
using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class UserActivityAfterWaitTests
{
    private const int YieldMs = 3000;
    private const uint Before = 1000;
    private const uint Now = 9000;

    [Fact]
    public void Input_that_arrived_during_the_wait_is_a_person_and_is_remembered()
    {
        List<uint> recorded = new();

        YieldRefusal? refusal = UserActivityAfterWait.Evaluate(
            YieldMs, Before, Now - 100, Now, () => null, recorded.Add, yieldOverridden: false);

        refusal.Should().NotBeNull();
        refusal!.HumanIdleMs.Should().Be(100);
        recorded.Should().Equal(Now - 100);
    }

    [Fact]
    public void Without_new_input_the_session_record_decides()
    {
        UserActivityAfterWait.Evaluate(
            YieldMs, Before, Before, Now, () => null, _ => { }, yieldOverridden: false).Should().BeNull();
        UserActivityAfterWait.Evaluate(
            YieldMs, Before, Before, Now, () => 10, _ => { }, yieldOverridden: false)!.HumanIdleMs.Should().Be(10);
    }

    [Fact]
    public void With_the_policy_off_nothing_is_read_or_recorded()
    {
        YieldRefusal? refusal = UserActivityAfterWait.Evaluate(
            null, Before, Now, Now,
            () => throw new InvalidOperationException("read"),
            _ => throw new InvalidOperationException("recorded"),
            yieldOverridden: false);

        refusal.Should().BeNull();
    }
}
