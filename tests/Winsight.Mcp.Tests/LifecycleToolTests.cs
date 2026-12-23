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

using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class LifecycleToolTests
{
    private const int LaunchedPid = 999_999_990;
    private const int PreviousPid = 999_999_980;
    private const string AppPath = @"C:\app\fake.exe";

    private sealed class RunningProcess : ILaunchedProcess
    {
        public int Id => LaunchedPid;
        public bool HasExited => false;
        public int ExitCode => 0;

        public void Refresh()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeLaunchEnvironment : ILaunchEnvironment
    {
        private long _elapsedMs;

        public int Starts { get; private set; }

        public bool FileExists(string path) => true;

        public ILaunchedProcess Start(ProcessStartInfo startInfo)
        {
            Starts++;
            return new RunningProcess();
        }

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) =>
            Starts == 0
                ? []
                : [new WindowDescriptor(
                    LaunchedPid, 0x50, "Fake", "fake", true, 0, 0, 800, 600, WindowClassifier.KindMain, "Window")];

        public ICloseableProcess? FindProcess(int processId) => null;

        public string? AliasPackageFamily(string path) => null;

        public string? ProcessPackageFamily(int processId) => null;

        public int ActivateApplication(string appId, string? arguments) => throw new NotSupportedException();

        public IReadOnlyList<int> HostedByWindow(long windowHandle) => [];

        public int? WindowOwner(long windowHandle) => null;

        public bool WindowExists(long windowHandle) => false;

        public int PostClose(long windowHandle) => 0;

        public long ElapsedMs() => _elapsedMs;

        public void Sleep(int milliseconds) => _elapsedMs += milliseconds;
    }

    private static JsonElement Launch(FakeLaunchEnvironment environment, SessionTarget target, bool setAsTarget = true)
    {
        string emptyProfiles = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
        string json = LifecycleTool.LaunchApp(
            new AppLauncher(environment), target, new ApplicationProfiles(emptyProfiles), AppPath,
            setAsTarget: setAsTarget);
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void WithVariables(Action body, params (string Name, string Value)[] variables)
    {
        string?[] before = variables.Select(v => Environment.GetEnvironmentVariable(v.Name)).ToArray();
        try
        {
            foreach ((string name, string value) in variables)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
            body();
        }
        finally
        {
            for (int i = 0; i < variables.Length; i++)
            {
                Environment.SetEnvironmentVariable(variables[i].Name, before[i]);
            }
        }
    }

    [Fact]
    public void Launch_reports_that_the_target_was_set()
    {
        SessionTarget target = new();

        JsonElement data = Launch(new FakeLaunchEnvironment(), target).GetProperty("data");

        data.GetProperty("targetSet").GetBoolean().Should().BeTrue();
        data.TryGetProperty("targetError", out _).Should().BeFalse();
        target.ProcessId.Should().Be(LaunchedPid);
    }

    [Fact]
    public void Launch_without_setAsTarget_keeps_the_previous_target()
    {
        SessionTarget target = new();
        target.Set(PreviousPid);

        JsonElement data = Launch(new FakeLaunchEnvironment(), target, setAsTarget: false).GetProperty("data");

        data.GetProperty("targetSet").GetBoolean().Should().BeFalse();
        data.TryGetProperty("targetError", out _).Should().BeFalse();
        target.ProcessId.Should().Be(PreviousPid);
    }

    [Fact]
    public void Refused_target_is_reported_and_the_previous_target_is_cleared()
    {
        SessionTarget target = new();
        target.Set(PreviousPid, "editor");

        WithVariables(
            () =>
            {
                JsonElement result = Launch(new FakeLaunchEnvironment(), target);

                result.GetProperty("success").GetBoolean().Should().BeTrue();
                JsonElement data = result.GetProperty("data");
                data.GetProperty("targetSet").GetBoolean().Should().BeFalse();
                data.GetProperty("targetError").GetString().Should()
                    .Contain(ToolAccessPolicy.AllowedProcessIdsVariable).And.Contain("cleared");
                target.ProcessId.Should().BeNull();
                target.Aliases.Should().ContainKey("editor");
            },
            (ToolAccessPolicy.AllowedProcessIdsVariable, "1"));
    }

    [Fact]
    public void Dry_run_refuses_an_executable_the_real_launch_would_refuse()
    {
        FakeLaunchEnvironment environment = new();

        WithVariables(
            () =>
            {
                JsonElement result = Launch(environment, new SessionTarget());

                result.GetProperty("success").GetBoolean().Should().BeFalse();
                result.GetProperty("error").GetString().Should()
                    .Contain(ToolAccessPolicy.AllowedExecutablePathsVariable);
                environment.Starts.Should().Be(0);
            },
            (ToolAccessPolicy.DryRunVariable, "1"),
            (ToolAccessPolicy.AllowedExecutablePathsVariable, @"C:\app\other.exe"));
    }

    [Fact]
    public void Dry_run_previews_an_allowed_launch_without_starting_it()
    {
        FakeLaunchEnvironment environment = new();

        WithVariables(
            () =>
            {
                JsonElement data = Launch(environment, new SessionTarget()).GetProperty("data");

                data.GetProperty("dryRun").GetBoolean().Should().BeTrue();
                environment.Starts.Should().Be(0);
            },
            (ToolAccessPolicy.DryRunVariable, "1"),
            (ToolAccessPolicy.AllowedExecutablePathsVariable, AppPath));
    }

    [Fact]
    public void Close_app_forwards_its_grace_period()
    {
        string json = LifecycleTool.CloseApp(
            new AppLauncher(new FakeLaunchEnvironment()), new SessionTarget(), processId: LaunchedPid, timeoutMs: 0);

        using JsonDocument document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        document.RootElement.GetProperty("error").GetString().Should().Contain("timeoutMs");
    }
}
