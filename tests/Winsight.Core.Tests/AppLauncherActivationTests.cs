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

public sealed class AppLauncherActivationTests
{
    private const string Family = "Vendor.App_abc";
    private const int HostPid = 900;
    private const int ChildPid = 901;

    private static readonly InstalledApplication Packaged = new("App", Family + "!App", PackageFamily: Family);

    private static LaunchResult Activate(ApplicationDesktop desktop, string? title = null)
    {
        OperationResult result = new AppLauncher(desktop).Activate(
            Packaged, waitForWindowTitle: title, timeoutMs: 600);
        result.Success.Should().BeTrue(result.Error);
        return (LaunchResult)result.Data!;
    }

    [Fact]
    public void The_window_of_the_activated_process_is_returned()
    {
        ApplicationDesktop desktop = new();
        desktop.Add(ApplicationDesktop.Window(7, 1));
        desktop.Add(ApplicationDesktop.Window(ApplicationDesktop.Pid, 2));

        LaunchResult launched = Activate(desktop);

        launched.ProcessId.Should().Be(ApplicationDesktop.Pid);
        launched.AppProcessId.Should().BeNull();
        desktop.Activations.Should().ContainSingle().Which.AppId.Should().Be(Packaged.AppId);
    }

    [Fact]
    public void The_frame_that_shows_the_activated_process_wins_and_keeps_both_ids()
    {
        ApplicationDesktop desktop = new();
        desktop.Add(ApplicationDesktop.Window(HostPid, 1, "ApplicationFrameHost"));
        desktop.Add(ApplicationDesktop.Window(HostPid, 2, "ApplicationFrameHost"));
        desktop.Framed[1] = [1234];
        desktop.Framed[2] = [ApplicationDesktop.Pid];

        LaunchResult launched = Activate(desktop);

        launched.Window.WindowHandle.Should().Be(2);
        launched.ProcessId.Should().Be(HostPid);
        launched.AppProcessId.Should().Be(ApplicationDesktop.Pid);
    }

    [Fact]
    public void A_window_of_another_process_of_the_package_is_recognised()
    {
        ApplicationDesktop desktop = new();
        desktop.Add(ApplicationDesktop.Window(7, 1));
        desktop.Families[ChildPid] = Family;
        // Shown after the call: a live process never gets a window that was already open.
        desktop.Sleeping = () =>
        {
            desktop.Sleeping = null;
            desktop.Add(ApplicationDesktop.Window(ChildPid, 2));
        };

        Activate(desktop).ProcessId.Should().Be(ChildPid);
    }

    [Fact]
    public void A_core_window_with_no_frame_is_taken_only_at_the_end()
    {
        ApplicationDesktop desktop = new();
        desktop.Add(ApplicationDesktop.Window(
            ApplicationDesktop.Pid, 3, className: "Windows.UI.Core.CoreWindow"));

        Activate(desktop).Window.WindowHandle.Should().Be(3);
        desktop.ElapsedMs().Should().BeGreaterThan(600);
    }

    [Fact]
    public void No_window_of_the_application_is_a_window_timeout()
    {
        ApplicationDesktop desktop = new();
        desktop.Add(ApplicationDesktop.Window(7, 1));
        desktop.Add(ApplicationDesktop.Window(ApplicationDesktop.Pid, 2, title: "Splash"));

        OperationResult result = new AppLauncher(desktop).Activate(
            Packaged, waitForWindowTitle: "Ready", timeoutMs: 300);

        result.Success.Should().BeFalse();
        JsonSerializer.SerializeToElement(result.Data).GetProperty("code").GetString().Should().Be("window_timeout");
    }

    [Fact]
    public void Variables_are_merged_over_the_inherited_ones_and_null_removes_one()
    {
        ApplicationDesktop desktop = new();
        desktop.Add(ApplicationDesktop.Window(ApplicationDesktop.Pid, 1));

        new AppLauncher(desktop).Launch(
            @"C:\app\a.exe",
            environment: new Dictionary<string, string?> { ["WINSIGHT_TEST_ADDED"] = "one", ["PATH"] = null });

        desktop.Started!.Environment.Should().ContainKey("WINSIGHT_TEST_ADDED").WhoseValue.Should().Be("one");
        desktop.Started.Environment.Keys.Should().NotContain(
            key => key.Equals("PATH", StringComparison.OrdinalIgnoreCase));
        desktop.Started.Environment.Keys.Should().Contain(
            key => key.Equals("SystemRoot", StringComparison.OrdinalIgnoreCase));
    }
}
