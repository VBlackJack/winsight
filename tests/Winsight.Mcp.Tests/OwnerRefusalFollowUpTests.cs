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
using System.Runtime.Versioning;
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.Processes;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.WebView2;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

[SupportedOSPlatform("windows")]
public sealed class OwnerRefusalFollowUpTests
{
    private const int HostPid = 999_999_930;
    private const int ShellPid = 999_999_920;
    private const int WebViewPid = 999_999_910;
    private const int LaunchedPid = 999_999_900;
    private const int Port = 9222;
    private const string ButtonName = "Button";

    [Theory]
    [InlineData("policy_denied")]
    [InlineData("own_host_protected")]
    [InlineData("stopped_by_user")]
    public void A_repeated_owner_refusal_never_suggests_another_tool(string code)
    {
        SessionMemory memory = new();

        AgentFailure.BuildHint("act_verified", "blocked", $"{code}: refused.", memory);
        JsonElement hint = JsonSerializer.SerializeToElement(
            AgentFailure.BuildHint("act_verified", "blocked", $"{code}: refused.", memory),
            Serialization.JsonOptions.Default);

        hint.GetProperty("loopWarning").GetProperty("pivotSuggestion").GetString().Should()
            .Be("The owner set this limit: stop and tell the user, do not try another tool.");
    }

    [Fact]
    public async Task A_refused_macro_leaves_no_tool_to_recover_with()
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DryRunVariable, null)
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.IsOwnHost = id => id == HostPid;
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        await server.CallAsync("set_target", $$"""{"processId":{{HostPid}}}""");
        await server.CallAsync("act_and_observe", """{"step":{"action":"click","automationId":"x"}}""");

        JsonElement refused = await StateAsync(server);
        scope.Stop.Set();
        JsonElement stopped = await StateAsync(server);

        refused.GetProperty("lastFailure").TryGetProperty("suggestedTool", out _).Should().BeFalse();
        refused.GetProperty("recommendedNextStep").GetString().Should().Be("tell the user: the owner set this limit");
        stopped.GetProperty("recommendedNextStep").GetString().Should()
            .Be("the person stopped Winsight: tell the user and wait");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_launch_into_a_denied_process_withholds_the_window_title(bool setAsTarget)
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DryRunVariable, null)
            .Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");
        ToolAccessPolicy.ReadProcessName = _ => new ProcessNameReading(true, "keepass");

        string json = LifecycleTool.LaunchApp(
            new AppLauncher(new LaunchEnvironment()), new SessionTarget(),
            new ApplicationProfiles(Path.Combine(scope.Directory, "profiles")), @"C:\app\starter.exe",
            setAsTarget: setAsTarget);

        json.Should().NotContain("Family.kdbx");
        GuardrailScope.Parse(json).GetProperty("data").GetProperty("window").GetProperty("title").GetString()
            .Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_port_owned_by_a_host_application_is_refused_for_input_through_an_ancestor(bool acts)
    {
        using GuardrailScope scope = new GuardrailScope().Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.IsOwnHost = id => id == HostPid;

        OperationResult? denied = CdpEndpointPolicy.DenyUnauthorizedPort(Detector(), ShellPid, Port, acts);

        if (acts)
        {
            denied!.Error.Should().StartWith($"own_host_protected: process {HostPid} ");
        }
        else
        {
            denied.Should().BeNull();
        }
    }

    [Fact]
    public void A_port_owned_by_a_denied_application_is_refused_even_to_reads()
    {
        using GuardrailScope scope = new GuardrailScope().Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");
        ToolAccessPolicy.ReadProcessName = id => new ProcessNameReading(true, id == HostPid ? "keepass" : "explorer");

        OperationResult? denied = CdpEndpointPolicy.DenyUnauthorizedPort(Detector(), ShellPid, Port, acts: false);

        denied!.Error.Should().StartWith($"policy_denied: Process {HostPid} ");
    }

    [Fact]
    public void A_refusal_raised_as_an_exception_keeps_its_data()
    {
        JsonElement result = GuardrailScope.Parse(ToolSafety.SafeInvoke(
            () => throw new InvalidOperationException("stopped_by_user: Typing stopped."),
            cancellationToken: TestContext.Current.CancellationToken));

        GuardrailScope.Code(result).Should().Be("stopped_by_user");
        result.GetProperty("data").GetProperty("retryable").GetBoolean().Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_verified_action_on_a_host_process_is_refused(bool dryRun)
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DryRunVariable, null)
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.IsOwnHost = id => id == Environment.ProcessId;
        SceneStore store = Store();
        SceneStore.Entry entry = VerifiedSceneTool.Capture(store, Environment.ProcessId, title: null);
        SceneAction request = new(
            entry.Id, "e1", "activate", new SceneExpectation("exists", Locator: new ElementLocator(Name: ButtonName)),
            TimeoutMs: 1, DryRun: dryRun);

        JsonElement result = GuardrailScope.Parse(
            await VerifiedSceneTool.Execute(store, request, TestContext.Current.CancellationToken));

        GuardrailScope.Code(result).Should().Be("own_host_protected");
        result.GetProperty("dispatched").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task A_batch_of_reads_on_a_host_process_runs_and_a_click_in_it_does_not()
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DryRunVariable, null)
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.IsOwnHost = id => id == HostPid;
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        const string Read = """{"action":"get_state","automationId":"x"}""";
        const string Click = """{"action":"click","automationId":"x"}""";

        string reads = await TextAsync(server, "run_steps", $$"""{"processId":{{HostPid}},"steps":[{{Read}}]}""");
        string mixed = await TextAsync(
            server, "run_steps", $$"""{"processId":{{HostPid}},"steps":[{{Read}},{{Click}}]}""");

        reads.Should().NotContain("own_host_protected");
        mixed.Should().Contain("own_host_protected");
    }

    [Fact]
    public async Task Observe_and_capture_scene_refuse_covered_screen_captures_while_a_list_is_set()
    {
        using GuardrailScope scope = new GuardrailScope().Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        SceneStore store = Store();
        SceneStore.Entry entry = VerifiedSceneTool.Capture(store, Environment.ProcessId, title: null);

        string observed = await TextAsync(server, "observe",
            $$"""{"processId":{{Environment.ProcessId}},"includeScreenshot":true,"captureSource":"screen","allowOccluded":true}""");
        CallToolResult captured = SceneScreenshotTool.Capture(
            store, entry.Id, captureSource: "screen", allowOccluded: true);

        GuardrailScope.Code(GuardrailScope.Parse(observed)).Should().Be("policy_denied");
        ((TextContentBlock)captured.Content[0]).Text.Should().Contain("policy_denied:");
    }

    private static async Task<string> TextAsync(InMemoryServer server, string tool, string arguments) =>
        ((TextContentBlock)(await server.CallAsync(tool, arguments)).Content[0]).Text;

    private static async Task<JsonElement> StateAsync(InMemoryServer server) =>
        GuardrailScope.Parse(await TextAsync(server, "get_agent_state", "{}")).GetProperty("data");

    // explorer (named by the caller), then a host application, then its WebView2 with an open port.
    private static WebView2Detector Detector() => new(
        (out IReadOnlyList<ProcessTableEntry> entries, out int error) =>
        {
            entries =
            [
                new ProcessTableEntry(ShellPid, 0, "explorer.exe"),
                new ProcessTableEntry(HostPid, ShellPid, "client.exe"),
                new ProcessTableEntry(WebViewPid, HostPid, "msedgewebview2.exe"),
            ];
            error = 0;
            return true;
        },
        _ => $"msedgewebview2.exe --remote-debugging-port={Port}",
        () => new Dictionary<int, HashSet<int>> { [Port] = [WebViewPid] });

    private static SceneStore Store()
    {
        SceneServices baseline = SceneServices.Default;
        return new SceneStore(new SceneServices(
            new ButtonDriver(), baseline.Windows, baseline.ManagedState, baseline.ElementState,
            baseline.WebView2, baseline.Capture, baseline.Invoker, baseline.VisualDiffer, baseline.Ocr,
            baseline.Profiles, new SessionMemory()));
    }

    private sealed class ButtonDriver : ISceneDriver
    {
        public SceneCapture Capture(
            int processId, string? title, int maximum, TimeSpan? timeBudget = null, TimeProvider? timeProvider = null)
        {
            WindowBounds bounds = new(0, 0, 800, 600);
            SceneElement button = new(
                "e1", "uia", "Button", ButtonName, null, true, true, false, null, bounds, ["activate"],
                new WindowIdentity(processId, 42, bounds), new ElementLocator(Name: ButtonName), "id-e1");
            return new SceneCapture(
                [new WindowDescriptor(processId, 42, "App", "app", true, 0, 0, 800, 600)], [button], false, "uia");
        }

        public OperationResult Act(
            SceneElement node, SceneAction action, IReadOnlyList<SceneElement> additional, Action beforeDispatch) =>
            OperationResult.Failure("the refusal must come before the dispatch");
    }

    private sealed class LaunchedProcess : ILaunchedProcess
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

    private sealed class LaunchEnvironment : ILaunchEnvironment
    {
        private long _elapsedMs;
        private bool _started;

        public bool FileExists(string path) => true;

        public ILaunchedProcess Start(ProcessStartInfo startInfo)
        {
            _started = true;
            return new LaunchedProcess();
        }

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) =>
            _started
                ? [new WindowDescriptor(
                    LaunchedPid, 0x50, "Family.kdbx - KeePass", "KeePass", true, 0, 0, 800, 600,
                    WindowClassifier.KindMain, "Window")]
                : [];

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
}
