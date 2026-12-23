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

public sealed class AppLauncherActivationOutcomeTests
{
    private const string Family = "Vendor.App_abc";
    private const int OldPid = 901;
    private const int TimeoutMs = 600;
    private const int CleanExitGraceMs = 2_000;
    private const int LongTimeoutMs = 10_000;

    private static readonly InstalledApplication Packaged = new("App", Family + "!App", PackageFamily: Family);

    private static OperationResult Activate(ApplicationDesktop desktop, int timeoutMs = TimeoutMs) =>
        new AppLauncher(desktop).Activate(Packaged, timeoutMs: timeoutMs);

    private static LaunchResult Launched(ApplicationDesktop desktop, int timeoutMs = TimeoutMs)
    {
        OperationResult result = Activate(desktop, timeoutMs);
        result.Success.Should().BeTrue(result.Error);
        return (LaunchResult)result.Data!;
    }

    private static JsonElement Data(OperationResult result) => JsonSerializer.SerializeToElement(result.Data);

    private static ApplicationDesktop WithOldPackageWindow(bool exited = false)
    {
        ApplicationDesktop desktop = new() { Exited = exited };
        desktop.Add(ApplicationDesktop.Window(OldPid, 1));
        desktop.Families[OldPid] = Family;
        return desktop;
    }

    [Fact]
    public void A_window_that_was_already_open_does_not_win_over_the_activated_process()
    {
        ApplicationDesktop desktop = WithOldPackageWindow();
        desktop.Sleeping = () =>
        {
            desktop.Sleeping = null;
            desktop.Add(ApplicationDesktop.Window(ApplicationDesktop.Pid, 2));
        };

        Launched(desktop).ProcessId.Should().Be(ApplicationDesktop.Pid);
    }

    [Fact]
    public void A_redirected_activation_takes_the_open_window_without_waiting()
    {
        ApplicationDesktop desktop = WithOldPackageWindow(exited: true);

        Launched(desktop, LongTimeoutMs).ProcessId.Should().Be(OldPid);
        desktop.ElapsedMs().Should().BeInRange(CleanExitGraceMs, LongTimeoutMs - 1);
    }

    [Fact]
    public void An_activated_process_that_ended_is_not_reported_as_running()
    {
        ApplicationDesktop desktop = new() { Exited = true };

        OperationResult result = Activate(desktop);

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be("exited_during_startup");
        Data(result).GetProperty("processId").GetInt32().Should().Be(ApplicationDesktop.Pid);
        Data(result).TryGetProperty("stillRunning", out _).Should().BeFalse();
        desktop.ElapsedMs().Should().BeGreaterThan(TimeoutMs);
    }

    [Fact]
    public void An_untitled_main_window_of_the_activated_process_is_found()
    {
        ApplicationDesktop desktop = new();
        desktop.Add(ApplicationDesktop.Window(ApplicationDesktop.Pid, 2, title: string.Empty));

        Launched(desktop).Window.WindowHandle.Should().Be(2);
    }

    [Fact]
    public void The_main_window_wins_over_a_dialog_listed_before_it()
    {
        ApplicationDesktop desktop = new();
        desktop.Add(ApplicationDesktop.Window(ApplicationDesktop.Pid, 2) with { Kind = "dialog" });
        desktop.Add(ApplicationDesktop.Window(ApplicationDesktop.Pid, 3));

        Launched(desktop).Window.WindowHandle.Should().Be(3);
    }

    [Fact]
    public void An_activation_that_does_not_answer_is_not_reported_as_failed()
    {
        ApplicationDesktop desktop = new() { ActivationFault = new TimeoutException("No answer.") };

        OperationResult result = Activate(desktop);

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be("activation_unconfirmed");
        Data(result).GetProperty("retryable").GetBoolean().Should().BeFalse();
        result.Error.Should().Contain("may still start").And.Contain("list_windows");
    }
}
