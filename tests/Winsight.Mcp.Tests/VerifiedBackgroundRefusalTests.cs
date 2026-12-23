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

/// <summary>act_verified says that backgroundOnly cannot do an action, and takes no recovery for it.</summary>
public sealed class VerifiedBackgroundRefusalTests
{
    private const string Code = "background_unsupported";
    private const string DriverMessage = "backgroundOnly: target does not support UIA Invoke or Toggle pattern.";
    private static readonly SceneExpectation Expect = new("window_open", WindowTitle: TruthDriver.MainTitle);

    private readonly TruthHarness _harness = new();

    [Fact]
    public async Task A_driver_refusal_keeps_its_code_and_takes_no_recovery()
    {
        _harness.Driver.OnAct = _ => OperationResult.FailureWith(DriverMessage, new { code = Code, retryable = false });

        JsonElement result = await Act("activate");

        TruthHarness.Status(result).Should().Be("stale", result.ToString());
        result.GetProperty("message").GetString().Should().Be(DriverMessage);
        result.GetProperty("dispatched").GetBoolean().Should().BeFalse();
        GuardrailScope.Code(result).Should().Be(Code);
        result.GetProperty("data").GetProperty("retryable").GetBoolean().Should().BeFalse();
        result.TryGetProperty("recovery", out _).Should().BeFalse(result.ToString());
        AssertOwnHint(result);
    }

    [Theory]
    [InlineData("focus", "uia")]
    [InlineData("activate", "vision")]
    public async Task A_refusal_made_before_the_driver_carries_the_same_code(string action, string source)
    {
        _harness.Driver.Elements[0] = TruthDriver.Element("e1", "Button", "Save", source) with { Actions = [action] };

        JsonElement result = await Act(action);

        TruthHarness.Status(result).Should().Be("blocked", result.ToString());
        GuardrailScope.Code(result).Should().Be(Code);
        result.GetProperty("data").GetProperty("retryable").GetBoolean().Should().BeFalse();
        AssertOwnHint(result);
    }

    [Fact]
    public async Task A_repeated_refusal_does_not_advise_a_broader_postcondition()
    {
        _harness.Driver.OnAct = _ => OperationResult.FailureWith(DriverMessage, new { code = Code, retryable = false });

        await Act("activate");
        JsonElement result = await Act("activate");

        string advice = result.GetProperty("hint").GetProperty("loopWarning").ToString();
        advice.Should().Contain("backgroundOnly").And.NotContain("any_change").And.NotContain("capture_scene");
    }

    [Fact]
    public void The_driver_refusal_names_the_code()
    {
        OperationResult refused = UiaSceneDriver.BackgroundRefusal(DriverMessage);

        refused.Error.Should().Be(DriverMessage);
        JsonElement data = JsonSerializer.SerializeToElement(refused.Data);
        data.GetProperty("code").GetString().Should().Be(Code);
        data.GetProperty("retryable").GetBoolean().Should().BeFalse();
    }

    // Refused before the desktop lease and before any element is looked up.
    [Fact]
    public void The_driver_refuses_a_focus_action_in_the_background_with_the_code()
    {
        SceneElement node = TruthDriver.Element("e1", "Button", "Save");

        OperationResult refused = new UiaSceneDriver().Act(
            node, new SceneAction("o", "e1", "focus", Expect, BackgroundOnly: true), [], () => { });

        JsonSerializer.SerializeToElement(refused.Data).GetProperty("code").GetString().Should().Be(Code);
    }

    private static void AssertOwnHint(JsonElement result)
    {
        JsonElement hint = result.GetProperty("hint");
        hint.GetProperty("code").GetString().Should().Be(Code);
        hint.GetProperty("guidance").GetString().Should()
            .Contain("Do not retry with backgroundOnly=true").And.Contain("nothing was sent");
    }

    private async Task<JsonElement> Act(string action)
    {
        SceneStore.Entry entry = _harness.Observe();
        SceneAction request = new(entry.Id, "e1", action, Expect, TimeoutMs: 1, BackgroundOnly: true);
        return GuardrailScope.Parse(await VerifiedSceneTool.Execute(_harness.Store, request, TestContext.Current.CancellationToken));
    }
}
