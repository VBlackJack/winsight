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
using Winsight.Core.Modules.Lifecycle;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class AppLauncherReusedProcessTests
{
    private const int RunningPid = 901;

    private static LaunchResult HandOff(TimeSpan? startedAfterCall)
    {
        ApplicationDesktop desktop = new() { StarterExits = true };
        desktop.Starting = () => desktop.Add(ApplicationDesktop.Window(RunningPid, 1, name: "a"));
        if (startedAfterCall is { } offset)
        {
            desktop.StartTimes[RunningPid] = desktop.Now + offset;
        }

        OperationResult result = new AppLauncher(desktop).Launch(@"C:\app\a.exe");

        result.Success.Should().BeTrue(result.Error);
        return (LaunchResult)result.Data!;
    }

    [Fact]
    public void A_window_of_a_process_older_than_the_call_is_marked_as_reused() =>
        HandOff(TimeSpan.FromMinutes(-1)).ReusedRunningProcess.Should().BeTrue();

    [Fact]
    public void A_newer_process_is_not_marked() =>
        HandOff(TimeSpan.FromSeconds(1)).ReusedRunningProcess.Should().BeNull();

    [Fact]
    public void An_unreadable_start_time_marks_nothing() =>
        HandOff(null).ReusedRunningProcess.Should().BeNull();
}
