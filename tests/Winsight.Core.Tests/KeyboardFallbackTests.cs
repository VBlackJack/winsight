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
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class KeyboardFallbackTests
{
    [Fact]
    public void Waits_until_the_target_takes_the_foreground()
    {
        int checks = 0;
        List<int> waits = new();

        KeyboardFallback.WaitForTarget(() => ++checks == 3, waits.Add).Should().BeTrue();

        waits.Should().Equal(KeyboardFallback.ForegroundPollMs, KeyboardFallback.ForegroundPollMs);
    }

    [Fact]
    public void Gives_up_after_the_bounded_wait()
    {
        int waited = 0;

        KeyboardFallback.WaitForTarget(() => false, milliseconds => waited += milliseconds).Should().BeFalse();

        waited.Should().Be(KeyboardFallback.ForegroundWaitMs);
    }

    [Fact]
    public void Typing_stops_at_the_first_character_after_the_loss()
    {
        List<char> typed = new();

        int sent = KeyboardFallback.Send("secret", () => typed.Count < 2, typed.Add);

        sent.Should().Be(2);
        typed.Should().Equal('s', 'e');
    }
}
