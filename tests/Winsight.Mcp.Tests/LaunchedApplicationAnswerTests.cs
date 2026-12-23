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

public sealed class LaunchedApplicationAnswerTests
{
    private const int LaunchedPid = 999_999_840;
    private const string CallerArgument = "caller-argument.txt";

    private static readonly InstalledApplication Editor =
        new("Editor", "editor-id", @"C:\apps\editor.exe", "--profile main");

    private static readonly InstalledApplication Packaged =
        new("Store App", "Vendor.App_abc!App", PackageFamily: "Vendor.App_abc");

    private sealed class Catalog : IApplicationCatalog
    {
        public IReadOnlyList<InstalledApplication> List() => [Editor, Packaged];

        public string? PackagedExecutableName(InstalledApplication application) => "store.exe";
    }

    private sealed class Desktop : ILaunchEnvironment, ILaunchedProcess
    {
        private long _elapsedMs;
        private bool _running;

        public int Id => LaunchedPid;
        public bool HasExited => false;
        public int ExitCode => 0;

        public ILaunchedProcess Start(ProcessStartInfo startInfo)
        {
            _running = true;
            return this;
        }

        public int ActivateApplication(string appId, string? arguments)
        {
            _running = true;
            return LaunchedPid;
        }

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) => _running
            ? [new WindowDescriptor(LaunchedPid, 0x50, "Window", "editor", true, 0, 0, 800, 600)]
            : [];

        public bool FileExists(string path) => true;

        public ICloseableProcess? FindProcess(int processId) => null;

        public string? AliasPackageFamily(string path) => null;

        public string? ProcessPackageFamily(int processId) => null;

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

    private static GuardrailScope Scope() => new GuardrailScope()
        .Set(ToolAccessPolicy.DryRunVariable, null)
        .Set(ToolAccessPolicy.AllowedExecutablePathsVariable, null)
        .Set(ToolAccessPolicy.AllowedProcessIdsVariable, null)
        .Set(ToolAccessPolicy.AllowedProcessNamesVariable, null)
        .Set(ToolAccessPolicy.DeniedProcessNamesVariable, null);

    private static JsonElement Launch(GuardrailScope scope, string? app = null, string? path = null) =>
        GuardrailScope.Parse(LifecycleTool.LaunchApp(
            new AppLauncher(new Desktop(), new Catalog()), new SessionTarget(),
            new ApplicationProfiles(Path.Combine(scope.Directory, "profiles")),
            path, CallerArgument, app: app));

    [Theory]
    [InlineData("editor", "Editor", "editor-id", "--profile main")]
    [InlineData("Store App", "Store App", "Vendor.App_abc!App", null)]
    [InlineData("store.exe", "Store App", "Vendor.App_abc!App", null)]
    [InlineData("STORE", "Store App", "Vendor.App_abc!App", null)]
    public void A_launch_by_name_says_what_was_started(string app, string name, string appId, string? arguments)
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope();

        JsonElement result = Launch(scope, app);

        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        JsonElement started = result.GetProperty("data").GetProperty("application");
        started.GetProperty("name").GetString().Should().Be(name);
        started.GetProperty("appId").GetString().Should().Be(appId);
        (started.TryGetProperty("arguments", out JsonElement value) ? value.GetString() : null)
            .Should().Be(arguments);
    }

    [Fact]
    public void A_denied_packaged_application_is_refused_by_its_executable_name()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope().Set(ToolAccessPolicy.DeniedProcessNamesVariable, "store");

        GuardrailScope.Code(Launch(scope, "store.exe")).Should().Be("policy_denied");
    }

    [Fact]
    public void A_refused_target_still_says_what_was_started()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope().Set(ToolAccessPolicy.AllowedProcessIdsVariable, "1");

        JsonElement data = Launch(scope, "Editor").GetProperty("data");

        data.GetProperty("application").GetProperty("appId").GetString().Should().Be("editor-id");
    }

    [Fact]
    public void A_launch_by_path_has_no_application()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope();

        JsonElement result = Launch(scope, path: @"C:\apps\editor.exe");

        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        result.GetProperty("data").TryGetProperty("application", out _).Should().BeFalse();
    }
}
