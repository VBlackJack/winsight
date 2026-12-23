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

/// <summary>An activated process that ends: a crash, or a hand-over to another process.</summary>
public sealed class AppLauncherActivationExitTests
{
    private const string Family = "Vendor.App_abc";
    private const int OldPid = 901;
    private const int NewPid = 902;
    private const int TimeoutMs = 10_000;
    private const int GraceMs = 2_000;

    private static readonly InstalledApplication Packaged = new("App", Family + "!App", PackageFamily: Family);

    private static OperationResult Activate(ApplicationDesktop desktop) =>
        new AppLauncher(desktop).Activate(Packaged, timeoutMs: TimeoutMs);

    private static JsonElement Data(OperationResult result) => JsonSerializer.SerializeToElement(result.Data);

    private static void ShowLater(ApplicationDesktop desktop, int processId, int afterMs)
    {
        desktop.Families[processId] = Family;
        desktop.Sleeping = () =>
        {
            if (desktop.ElapsedMs() >= afterMs)
            {
                desktop.Sleeping = null;
                desktop.Add(ApplicationDesktop.Window(processId, 2));
            }
        };
    }

    [Fact]
    public void A_crash_is_reported_at_once_with_its_exit_code()
    {
        ApplicationDesktop desktop = new() { Exited = true, ActivatedExitCode = 3 };
        desktop.Add(ApplicationDesktop.Window(OldPid, 1));
        desktop.Families[OldPid] = Family;

        OperationResult result = Activate(desktop);

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be("exited_during_startup");
        Data(result).GetProperty("exitCode").GetInt32().Should().Be(3);
        desktop.ElapsedMs().Should().Be(0);
        desktop.DisposedHandles.Should().Be(desktop.OpenedHandles).And.Be(1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public void A_new_window_shown_after_the_exit_wins_over_an_older_one(int? exitCode)
    {
        ApplicationDesktop desktop = new() { Exited = true, ActivatedExitCode = exitCode };
        desktop.Add(ApplicationDesktop.Window(OldPid, 1));
        desktop.Families[OldPid] = Family;
        ShowLater(desktop, NewPid, afterMs: 500);

        OperationResult result = Activate(desktop);

        ((LaunchResult)result.Data!).Window.WindowHandle.Should().Be(2);
        desktop.DisposedHandles.Should().Be(1);
    }

    [Fact]
    public void An_older_window_is_returned_after_the_grace_period()
    {
        ApplicationDesktop desktop = new() { Exited = true };
        desktop.Add(ApplicationDesktop.Window(OldPid, 1));
        desktop.Families[OldPid] = Family;

        OperationResult result = Activate(desktop);

        ((LaunchResult)result.Data!).ProcessId.Should().Be(OldPid);
        desktop.ElapsedMs().Should().BeInRange(GraceMs, TimeoutMs - 1);
    }

    [Fact]
    public void Without_an_older_window_a_slow_hand_over_is_still_found()
    {
        ApplicationDesktop desktop = new() { Exited = true };
        ShowLater(desktop, NewPid, afterMs: GraceMs * 2);

        OperationResult result = Activate(desktop);

        ((LaunchResult)result.Data!).ProcessId.Should().Be(NewPid);
    }

    [Fact]
    public void Nothing_after_a_clean_exit_is_not_worth_launching_again()
    {
        ApplicationDesktop desktop = new() { Exited = true };

        OperationResult result = Activate(desktop);

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be("exited_during_startup");
        Data(result).GetProperty("retryable").GetBoolean().Should().BeFalse();
        Data(result).TryGetProperty("launched", out _).Should().BeFalse();
        result.Error.Should().Contain("another process").And.Contain("list_windows").And.Contain("at once");
    }
}
