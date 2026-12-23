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
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// act_verified on a minimized packaged application: what the frame shows once
/// raised is asked through the real policy. Nothing is brought forward or sent.
/// </summary>
public sealed class VerifiedRaisedWindowTests : IDisposable
{
    private const int HostedPid = 999_999_932;

    private readonly GuardSeams _seams = new();
    private readonly GuardrailScope _scope = new();
    private readonly TruthHarness _harness = new();

    public VerifiedRaisedWindowTests()
    {
        _scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass")
            .Set(ToolAccessPolicy.AllowedProcessIdsVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, null)
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null)
            .Set(ToolAccessPolicy.DryRunVariable, null);
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == HostedPid ? "keepass" : "ApplicationFrameHost");
        // Minimized when observed: the frame shows nothing until it is raised.
        ToolAccessPolicy.HostedByFrame = _ => [];
        ToolAccessPolicy.IsOwnHost = _ => false;
        ToolAccessPolicy.Wait = _ => { };
    }

    public void Dispose()
    {
        _seams.Dispose();
        _scope.Dispose();
    }

    [Theory]
    [InlineData(true, ToolAccessPolicy.PolicyDeniedCode)]
    [InlineData(false, ToolAccessPolicy.FrameContentUnknownCode)]
    public async Task A_refusal_after_the_focus_is_not_dispatched_and_reads_the_window_no_further(
        bool attached, string code)
    {
        ToolAccessPolicy.HostedInWindow = _ => attached ? [HostedPid] : [];
        _harness.Driver.OnAct = dispatch => RaisedGate.Open(
            ToolAccessPolicy.RaisedWindowRefusal, WindowApproach.Focus,
            [_harness.Driver.Elements[0].Window], _ => true, () => { }, dispatch) ?? OperationResult.Ok();
        SceneStore.Entry entry = _harness.Observe();
        SceneAction request = new(
            entry.Id, "e1", "activate", new SceneExpectation("window_open", WindowTitle: TruthDriver.MainTitle),
            TimeoutMs: 1);

        JsonElement result = GuardrailScope.Parse(
            await VerifiedSceneTool.Execute(_harness.Store, request, TestContext.Current.CancellationToken));

        TruthHarness.Status(result).Should().Be("blocked", result.ToString());
        result.GetProperty("dispatched").GetBoolean().Should().BeFalse();
        GuardrailScope.Code(result).Should().Be(code);
        result.GetProperty("message").GetString().Should().Contain("asked to take the keyboard focus");
        result.TryGetProperty("recovery", out _).Should().BeFalse(result.ToString());
        _harness.Driver.Acts.Should().Be(0);
    }

    [Fact]
    public void The_server_driver_asks_the_policy_of_a_raised_window() =>
        ((UiaSceneDriver)SceneServices.Default.Driver).RaisedCheck!.Method.Name
            .Should().Be(nameof(ToolAccessPolicy.RaisedWindowRefusal));
}
