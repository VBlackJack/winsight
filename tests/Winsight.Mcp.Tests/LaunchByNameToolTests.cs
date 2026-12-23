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
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class LaunchByNameToolTests
{
    private const int LaunchedPid = 999_999_870;
    private const int PreviousPid = 999_999_860;
    private const string Secret = "sentinel-6f1c2b9e-value";
    private const string PackagedId = "Vendor.App_abc!App";

    private static readonly InstalledApplication Editor =
        new("Editor", "editor-id", @"C:\apps\editor.exe", "--profile main");

    private static readonly InstalledApplication Packaged =
        new("Store App", PackagedId, PackageFamily: "Vendor.App_abc");

    private static readonly InstalledApplication Manual = new("Manual", "manual-id", @"C:\apps\manual.chm");

    private sealed class Catalog(string? packagedExecutable = "store.exe") : IApplicationCatalog
    {
        public IReadOnlyList<InstalledApplication> List() => [Editor, Packaged, Manual];

        public string? PackagedExecutableName(InstalledApplication application) => packagedExecutable;
    }

    private sealed class Desktop : ILaunchEnvironment, ILaunchedProcess
    {
        private long _elapsedMs;

        public ProcessStartInfo? Started { get; private set; }
        public string? Activated { get; private set; }
        public bool Running => Started is not null || Activated is not null;

        public int Id => LaunchedPid;
        public bool HasExited => false;
        public int ExitCode => 0;

        public ILaunchedProcess Start(ProcessStartInfo startInfo)
        {
            Started = startInfo;
            return this;
        }

        public int ActivateApplication(string appId, string? arguments)
        {
            Activated = appId;
            return LaunchedPid;
        }

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) => Running
            ? [new WindowDescriptor(LaunchedPid, 0x50, "Private document", "editor", true, 0, 0, 800, 600)]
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

    private static JsonElement Launch(
        Desktop desktop,
        GuardrailScope scope,
        string? app = null,
        string? path = null,
        string? arguments = null,
        Dictionary<string, string?>? environment = null,
        SessionTarget? target = null,
        Catalog? catalog = null) =>
        GuardrailScope.Parse(LifecycleTool.LaunchApp(
            new AppLauncher(desktop, catalog ?? new Catalog()), target ?? new SessionTarget(),
            new ApplicationProfiles(Path.Combine(scope.Directory, "profiles")),
            path, arguments, app: app, environment: environment));

    [Theory]
    [InlineData(null, null)]
    [InlineData("Editor", @"C:\apps\editor.exe")]
    [InlineData(" ", null)]
    public void Exactly_one_of_path_and_app_is_required(string? app, string? path)
    {
        using GuardrailScope scope = Scope();
        Desktop desktop = new();

        JsonElement result = Launch(desktop, scope, app, path);

        GuardrailScope.Code(result).Should().Be("invalid_arguments");
        desktop.Running.Should().BeFalse();
    }

    [Fact]
    public void An_installed_program_starts_with_its_own_arguments_then_the_callers()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope();
        Desktop desktop = new();

        JsonElement result = Launch(desktop, scope, "editor", arguments: "file.txt");

        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        desktop.Started!.FileName.Should().Be(Editor.TargetPath);
        desktop.Started.Arguments.Should().Be("--profile main file.txt");
        result.GetProperty("data").GetProperty("window").GetProperty("title").GetString()
            .Should().Be("Private document");
    }

    [Fact]
    public void A_packaged_application_is_activated_and_never_started()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope();
        Desktop desktop = new();

        JsonElement result = Launch(desktop, scope, "Store App");

        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        desktop.Activated.Should().Be(PackagedId);
        desktop.Started.Should().BeNull();
    }

    [Fact]
    public void A_document_entry_is_not_launchable()
    {
        using GuardrailScope scope = Scope();
        Desktop desktop = new();

        GuardrailScope.Code(Launch(desktop, scope, "Manual")).Should().Be("app_not_launchable");
        desktop.Running.Should().BeFalse();
    }

    [Theory]
    [InlineData("Store App")]
    [InlineData("Editor")]
    public void The_allowed_executables_apply_to_applications_started_by_name(string app)
    {
        using GuardrailScope scope = Scope().Set(ToolAccessPolicy.AllowedExecutablePathsVariable, @"C:\apps\other.exe");
        Desktop desktop = new();

        GuardrailScope.Code(Launch(desktop, scope, app)).Should().Be("policy_denied");
        desktop.Running.Should().BeFalse();
    }

    [Fact]
    public void A_denied_program_is_refused_and_left_out_of_the_candidates()
    {
        using GuardrailScope scope = Scope().Set(ToolAccessPolicy.DeniedProcessNamesVariable, "editor");
        Desktop desktop = new();

        GuardrailScope.Code(Launch(desktop, scope, "Editor")).Should().Be("policy_denied");
        JsonElement missed = Launch(desktop, scope, "Edi");

        GuardrailScope.Code(missed).Should().Be("app_not_found");
        missed.GetProperty("data").GetProperty("candidates").GetArrayLength().Should().Be(0);
        desktop.Running.Should().BeFalse();
    }

    [Theory]
    [InlineData("store.exe", false)]
    [InlineData("store.exe", true)]
    [InlineData(null, false)]
    public void A_denied_or_unreadable_packaged_application_is_not_activated(string? executable, bool dryRun)
    {
        using GuardrailScope scope = Scope()
            .Set(ToolAccessPolicy.DeniedProcessNamesVariable, "store")
            .Set(ToolAccessPolicy.DryRunVariable, dryRun ? "1" : null);
        Desktop desktop = new();
        Catalog catalog = new(executable);

        GuardrailScope.Code(Launch(desktop, scope, "Store App", catalog: catalog)).Should().Be("policy_denied");
        JsonElement missed = Launch(desktop, scope, "Store", catalog: catalog);

        missed.GetProperty("data").GetProperty("candidates").GetArrayLength().Should().Be(0);
        desktop.Running.Should().BeFalse();
    }

    [Fact]
    public void A_packaged_application_that_is_not_denied_is_still_activated()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope().Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");
        ToolAccessPolicy.ReadProcessName = _ => new ProcessNameReading(true, "store");
        Desktop desktop = new();

        JsonElement result = Launch(desktop, scope, "Store App");

        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        desktop.Activated.Should().Be(PackagedId);
    }

    [Fact]
    public void An_entry_that_cannot_be_launched_is_not_a_candidate()
    {
        using GuardrailScope scope = Scope();

        JsonElement missed = Launch(new Desktop(), scope, "Manu");

        GuardrailScope.Code(missed).Should().Be("app_not_found");
        missed.GetProperty("data").GetProperty("candidates").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void A_preview_shows_what_was_resolved()
    {
        using GuardrailScope scope = Scope().Set(ToolAccessPolicy.DryRunVariable, "1");
        Desktop desktop = new();

        JsonElement preview = Launch(desktop, scope, "EDITOR.exe").GetProperty("data").GetProperty("preview");

        preview.GetProperty("name").GetString().Should().Be("Editor");
        preview.GetProperty("appId").GetString().Should().Be("editor-id");
        preview.GetProperty("executable").GetString().Should().Be(Editor.TargetPath);
        desktop.Running.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_refused_target_started_by_name_has_no_window_in_the_answer(bool allowedIds)
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope();
        if (allowedIds)
        {
            scope.Set(ToolAccessPolicy.AllowedProcessIdsVariable, "1");
        }
        else
        {
            scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");
            ToolAccessPolicy.ReadProcessName = _ => new ProcessNameReading(true, "keepass");
        }
        SessionTarget target = new();

        JsonElement result = Launch(new Desktop(), scope, "Editor", target: target);

        result.ToString().Should().NotContain("Private document");
        JsonElement data = result.GetProperty("data");
        data.TryGetProperty("window", out _).Should().BeFalse();
        data.GetProperty("targetSet").GetBoolean().Should().BeFalse();
        data.GetProperty("processId").GetInt32().Should().Be(LaunchedPid);
        target.ProcessId.Should().BeNull();
    }

    [Fact]
    public void Variables_reach_the_program_and_only_their_names_are_reported()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope();
        Desktop desktop = new();

        JsonElement result = Launch(
            desktop, scope, path: @"C:\apps\a.exe",
            environment: new Dictionary<string, string?> { ["B_TOKEN"] = Secret, ["A_FLAG"] = null });

        desktop.Started!.Environment["B_TOKEN"].Should().Be(Secret);
        result.ToString().Should().NotContain(Secret);
        result.GetProperty("data").GetProperty("environmentNames").EnumerateArray().Select(n => n.GetString())
            .Should().Equal("A_FLAG", "B_TOKEN");
    }

    [Fact]
    public void Variables_are_refused_while_the_allowed_executables_are_set()
    {
        using GuardrailScope scope = Scope().Set(ToolAccessPolicy.AllowedExecutablePathsVariable, @"C:\apps\a.exe");
        Desktop desktop = new();

        JsonElement result = Launch(
            desktop, scope, path: @"C:\apps\a.exe", environment: new() { ["B_TOKEN"] = Secret });

        GuardrailScope.Code(result).Should().Be("policy_denied");
        result.ToString().Should().NotContain(Secret);
        desktop.Running.Should().BeFalse();
    }

    [Fact]
    public void Variables_cannot_be_given_to_a_packaged_application()
    {
        using GuardrailScope scope = Scope();
        Desktop desktop = new();

        JsonElement result = Launch(desktop, scope, "Store App", environment: new() { ["B_TOKEN"] = Secret });

        GuardrailScope.Code(result).Should().Be("environment_unsupported");
        result.ToString().Should().NotContain(Secret);
        desktop.Running.Should().BeFalse();
    }

    [Fact]
    public async Task A_value_is_in_no_answer_trace_or_session_memory()
    {
        using GuardrailScope scope = Scope().Set(ToolAccessPolicy.DryRunVariable, "1");
        string traces = Path.Combine(scope.Directory, "traces");
        scope.Set(TraceRecorder.TraceDirectoryVariable, traces);
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        // Dry run over a path that does not exist: nothing could start.
        object[] environments =
        [
            new Dictionary<string, object> { ["B_TOKEN"] = Secret },
            new Dictionary<string, object> { ["B_TOKEN=" + Secret] = "1" },
            new Dictionary<string, object> { ["B_TOKEN"] = Secret, ["b_token"] = Secret },
            new Dictionary<string, object> { ["B_TOKEN"] = new[] { Secret } },
            Secret,
        ];
        string[] calls = environments
            .Select(environment => JsonSerializer.Serialize(new { path = @"C:\nowhere\sentinel.exe", environment }))
            .ToArray();

        List<string> answers = [];
        foreach (string arguments in calls)
        {
            answers.Add(await TextAsync(server, "launch_app", arguments));
        }
        answers.Add(await TextAsync(server, "get_agent_state", "{}"));
        answers.Add(await TextAsync(server, "get_session_memory", "{}"));

        answers[0].Should().Contain("environmentNames").And.Contain("B_TOKEN");
        answers.Should().NotContain(answer => answer.Contains(Secret, StringComparison.Ordinal));
        string traced = string.Concat(Directory.GetFiles(traces).Select(File.ReadAllText));
        traced.Should().Contain("launch_app").And.NotContain(Secret);
    }

    private static async Task<string> TextAsync(InMemoryServer server, string tool, string arguments)
    {
        CallToolResult result = await server.CallAsync(tool, arguments);
        return string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text));
    }
}
