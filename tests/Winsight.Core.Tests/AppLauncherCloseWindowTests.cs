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

using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Lifecycle;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class AppLauncherCloseWindowTests
{
    private const int Pid = ApplicationDesktop.Pid;

    private static ApplicationDesktop Desktop(ApplicationDesktop desktop)
    {
        desktop.Add(ApplicationDesktop.Window(Pid, 1));
        desktop.Add(ApplicationDesktop.Window(Pid, 2));
        desktop.Add(ApplicationDesktop.Window(7, 3));
        return desktop;
    }

    private static JsonElement Data(OperationResult result) => JsonSerializer.SerializeToElement(result.Data);

    [Fact]
    public void Closing_one_window_leaves_the_others_and_the_process()
    {
        ApplicationDesktop desktop = Desktop(new ApplicationDesktop { ExitsAfterLastWindow = true });

        OperationResult result = new AppLauncher(desktop).CloseWindow(Pid, 1);

        result.Data.Should().Be(new WindowClosedResult(Pid, 1, Closed: true, ProcessExited: false));
        desktop.Posted.Should().Equal(1);
        desktop.Open.Should().BeEquivalentTo([2L, 3L]);
    }

    [Fact]
    public void Closing_the_last_window_reports_the_exit()
    {
        ApplicationDesktop desktop = new() { ExitsAfterLastWindow = true };
        desktop.Add(ApplicationDesktop.Window(Pid, 1));

        OperationResult result = new AppLauncher(desktop).CloseWindow(Pid, 1);

        result.Data.Should().Be(new WindowClosedResult(Pid, 1, Closed: true, ProcessExited: true));
    }

    [Fact]
    public void A_window_that_stays_is_still_open_with_the_blocking_windows()
    {
        ApplicationDesktop desktop = Desktop(new ApplicationDesktop { ClosesWindows = false });

        OperationResult result = new AppLauncher(desktop).CloseWindow(Pid, 1, timeoutMs: 500);

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be("still_open");
        Data(result).GetProperty("blockingWindows").GetArrayLength().Should().Be(2);
        desktop.ElapsedMs().Should().BeGreaterThanOrEqualTo(500);
    }

    [Theory]
    [InlineData(3, "window_not_in_process")]
    [InlineData(99, "window_not_found")]
    public void A_handle_that_is_not_a_window_of_the_process_is_left_alone(long handle, string code)
    {
        ApplicationDesktop desktop = Desktop(new ApplicationDesktop());

        OperationResult result = new AppLauncher(desktop).CloseWindow(Pid, handle);

        Data(result).GetProperty("code").GetString().Should().Be(code);
        desktop.Posted.Should().BeEmpty();
    }

    [Fact]
    public void A_refused_close_message_is_access_denied()
    {
        const int AccessDenied = 5;
        ApplicationDesktop desktop = Desktop(new ApplicationDesktop { PostError = AccessDenied });

        Data(new AppLauncher(desktop).CloseWindow(Pid, 1)).GetProperty("code").GetString()
            .Should().Be("access_denied");
    }
}
