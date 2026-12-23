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
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class StopSwitchToolTests
{
    private const string ButtonName = "Button";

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

    [Fact]
    public void The_command_line_sets_and_clears_the_stop()
    {
        using GuardrailScope scope = new();
        StringWriter output = new();

        Program.TryRunStopVerb(["--stop"], scope.Stop, output).Should().BeTrue();
        scope.Stop.Read().Stopped.Should().BeTrue();
        Program.TryRunStopVerb(["--resume"], scope.Stop, output).Should().BeTrue();
        scope.Stop.Read().Stopped.Should().BeFalse();

        output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(2);
        Program.TryRunStopVerb([], scope.Stop, output).Should().BeFalse();
        Program.TryRunStopVerb(["--other"], scope.Stop, output).Should().BeFalse();
    }

    [Fact]
    public void Actions_are_refused_with_the_stop_code()
    {
        using GuardrailScope scope = new GuardrailScope().Set(ToolAccessPolicy.DryRunVariable, null);
        scope.Stop.Set();

        OperationResult? refused = ToolAccessPolicy.GuardMutation("click_point", null);

        refused!.Error.Should().StartWith("stopped_by_user:");
        AgentFailure.OwnerRefusalCode(refused.Error!).Should().Be("stopped_by_user");
        JsonSerializer.Serialize(AgentFailure.BuildHint("act_verified", "blocked", refused.Error!)).Should()
            .Contain("\"code\":\"stopped_by_user\"").And.Contain("\"suggestedTool\":null");
    }

    [Fact]
    public async Task A_background_verified_action_is_refused_too()
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DryRunVariable, null)
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        scope.Stop.Set();
        SceneServices baseline = SceneServices.Default;
        SceneStore store = new(new SceneServices(
            new ButtonDriver(), baseline.Windows, baseline.ManagedState, baseline.ElementState,
            baseline.WebView2, baseline.Capture, baseline.Invoker, baseline.VisualDiffer, baseline.Ocr,
            baseline.Profiles, new SessionMemory()));
        SceneStore.Entry entry = VerifiedSceneTool.Capture(store, Environment.ProcessId, title: null);
        SceneAction request = new(
            entry.Id, "e1", "activate", new SceneExpectation("exists", Locator: new ElementLocator(Name: ButtonName)),
            TimeoutMs: 1, BackgroundOnly: true);

        JsonElement result = GuardrailScope.Parse(
            await VerifiedSceneTool.Execute(store, request, TestContext.Current.CancellationToken));

        GuardrailScope.Code(result).Should().Be("stopped_by_user");
        result.GetProperty("dispatched").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void Agent_state_reports_the_guardrails()
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");

        JsonElement running = Guardrails();
        scope.Stop.Set();
        JsonElement stopped = Guardrails();

        running.GetProperty("stoppedByUser").GetBoolean().Should().BeFalse();
        running.TryGetProperty("stoppedSinceUtc", out _).Should().BeFalse();
        running.GetProperty("deniedProcessNamesConfigured").GetBoolean().Should().BeTrue();
        running.TryGetProperty("ownHostProtected", out _).Should().BeTrue();
        running.ToString().Should().NotContain("keepass");
        stopped.GetProperty("stoppedByUser").GetBoolean().Should().BeTrue();
        stopped.GetProperty("stoppedSinceUtc").GetDateTime().Should().BeAfter(DateTime.UnixEpoch);
    }

    private static JsonElement Guardrails() =>
        GuardrailScope.Parse(AgentExperienceTool.GetAgentState(new SessionTarget(), new SessionMemory()))
            .GetProperty("data").GetProperty("guardrails");
}
