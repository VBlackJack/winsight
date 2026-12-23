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
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A refusal raised after the first gate keeps its code.</summary>
public sealed class LeaseRefusalCodeTests
{
    [Theory]
    [InlineData("stopped_by_user", false)]
    [InlineData("session_locked", true)]
    [InlineData("user_active", true)]
    [InlineData("desktop_busy", true)]
    public async Task Act_verified_answers_a_refusal_of_the_lease_with_its_code(string code, bool retryable)
    {
        TruthHarness harness = new();
        harness.Driver.OnAct = _ => throw new InvalidOperationException($"{code}: raised by the lease.");

        JsonElement result = await harness.Act(new SceneExpectation("exists", Locator: new("save")));

        TruthHarness.Status(result).Should().Be("blocked");
        JsonElement data = result.GetProperty("data");
        data.GetProperty("code").GetString().Should().Be(code, result.ToString());
        data.GetProperty("retryable").GetBoolean().Should().Be(retryable);
        result.TryGetProperty("hint", out _).Should().BeTrue();
    }

    [Fact]
    public void A_step_stopped_while_it_ran_keeps_the_text_of_the_stop()
    {
        using GuardrailScope scope = new GuardrailScope();
        string stopped = $"{UserActivityPolicy.StoppedByUserCode}: the person stopped Winsight.";
        ScriptedWaits waits = new() { Script = (_, _) => throw new InvalidOperationException(stopped) };

        JsonElement run = GuardrailScope.Parse(RunStepsTool.RunSteps(
            waits.Runner(), new DiagnosticsObserver(), new SessionTarget(),
            [new BatchStep("wait", AutomationId: "x", Condition: "exists")], processId: Environment.ProcessId,
            cancellationToken: TestContext.Current.CancellationToken));

        JsonElement step = run.GetProperty("steps")[0];
        step.GetProperty("error").GetString().Should().Be(stopped);
        step.GetProperty("data").GetProperty("retryable").GetBoolean().Should().BeFalse();
    }
}
