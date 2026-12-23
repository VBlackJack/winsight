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
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A step after which the process is refused says why nothing was observed.</summary>
public sealed class UnobservedStepTests : IDisposable
{
    private const int AppPid = 999_999_910;

    private readonly GuardrailScope _scope = new GuardrailScope();

    public UnobservedStepTests()
    {
        _scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass")
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == AppPid ? "keepass" : "ApplicationFrameHost");
        ToolAccessPolicy.HostedByFrame = _ => [];
        ToolAccessPolicy.IsOwnHost = _ => false;
    }

    public void Dispose() => _scope.Dispose();

    [Fact]
    public void Act_and_observe_says_why_it_returns_no_elements()
    {
        ScriptedWaits waits = new()
        {
            Script = (_, _) =>
            {
                ToolAccessPolicy.HostedByFrame = _ => [AppPid];
                return OperationResult.Ok();
            },
        };

        JsonElement result = GuardrailScope.Parse(AgentExperienceTool.ActAndObserve(
            waits.Runner(), new UiSnapshotter(new WindowDiscovery(), new AffordanceScanner()),
            new AffordanceScanner(), new WindowCapture(), new SessionTarget(), new SessionMemory(),
            new BatchStep("wait", AutomationId: "x", Condition: "exists"), processId: Environment.ProcessId));

        JsonElement data = result.GetProperty("data");
        data.TryGetProperty("elements", out _).Should().BeFalse(result.ToString());
        data.GetProperty("notObserved").GetString().Should().StartWith("policy_denied:");
    }
}
