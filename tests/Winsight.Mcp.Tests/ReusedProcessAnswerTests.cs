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
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>Variables given to a launch that ends up in a process which was already running.</summary>
public sealed class ReusedProcessAnswerTests
{
    private const int StarterPid = 999_999_820;
    private const int RunningPid = 999_999_821;
    private const string Variable = "WINSIGHT_TEST_REUSED";

    private sealed class Desktop(DateTime runningSince) : ILaunchEnvironment, ILaunchedProcess
    {
        private long _elapsedMs;
        private bool _started;

        public int Id => StarterPid;
        public bool HasExited => true;
        public int ExitCode => 0;

        public ILaunchedProcess Start(ProcessStartInfo startInfo)
        {
            _started = true;
            return this;
        }

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) => _started
            ? [new WindowDescriptor(RunningPid, 0x60, "Window", "editor", true, 0, 0, 800, 600)]
            : [];

        public DateTime? ProcessStartTimeUtc(int processId) => runningSince;

        public bool FileExists(string path) => true;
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

        public void Refresh()
        {
        }

        public void Dispose()
        {
        }
    }

    private static JsonElement Launch(DateTime runningSince, Dictionary<string, string?>? environment)
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DryRunVariable, null)
            .Set(ToolAccessPolicy.AllowedExecutablePathsVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessIdsVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, null)
            .Set(ToolAccessPolicy.DeniedProcessNamesVariable, null);
        return GuardrailScope.Parse(LifecycleTool.LaunchApp(
            new AppLauncher(new Desktop(runningSince)), new SessionTarget(),
            new ApplicationProfiles(Path.Combine(scope.Directory, "profiles")),
            @"C:\apps\editor.exe", environment: environment))
            .GetProperty("data");
    }

    [Fact]
    public void A_reused_process_given_variables_is_answered_with_a_warning()
    {
        UnlockedSession.Require();

        JsonElement data = Launch(DateTime.UtcNow.AddMinutes(-5), new() { [Variable] = "1" });

        data.GetProperty("reusedRunningProcess").GetBoolean().Should().BeTrue();
        data.GetProperty("environmentNames")[0].GetString().Should().Be(Variable);
        data.GetProperty("warning").GetString().Should().Contain("already running").And.Contain("may not");
    }

    [Theory]
    [InlineData(-5, false)]
    [InlineData(5, true)]
    public void No_warning_without_variables_or_without_reuse(int startedMinutes, bool withVariables)
    {
        UnlockedSession.Require();

        JsonElement data = Launch(
            DateTime.UtcNow.AddMinutes(startedMinutes), withVariables ? new() { [Variable] = "1" } : null);

        data.TryGetProperty("warning", out _).Should().BeFalse();
    }
}
