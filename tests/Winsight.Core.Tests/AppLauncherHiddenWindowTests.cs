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

public sealed class AppLauncherHiddenWindowTests
{
    private const int TimeoutMs = 2_000;

    [Fact]
    public void A_window_that_is_hidden_instead_of_destroyed_is_closed()
    {
        ApplicationDesktop desktop = new() { HidesWindows = true };
        desktop.Add(ApplicationDesktop.Window(ApplicationDesktop.Pid, 1));

        OperationResult result = new AppLauncher(desktop).CloseWindow(ApplicationDesktop.Pid, 1, TimeoutMs);

        result.Data.Should().Be(new WindowClosedResult(
            ApplicationDesktop.Pid, 1, Closed: true, ProcessExited: false, Hidden: true));
        desktop.ElapsedMs().Should().BeLessThan(TimeoutMs);
    }

    [Fact]
    public void An_application_that_hides_its_window_and_then_ends_is_not_reported_as_hidden()
    {
        ApplicationDesktop desktop = new() { HidesWindows = true, ExitsAfterLastWindow = true };
        desktop.Add(ApplicationDesktop.Window(ApplicationDesktop.Pid, 1));

        OperationResult result = new AppLauncher(desktop).CloseWindow(ApplicationDesktop.Pid, 1, TimeoutMs);

        result.Data.Should().Be(new WindowClosedResult(
            ApplicationDesktop.Pid, 1, Closed: true, ProcessExited: true));
    }
}
