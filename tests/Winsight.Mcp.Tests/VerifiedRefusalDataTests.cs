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
/// The verified tools refuse for the state of the desktop with the same data as
/// the other input tools. The driver is a fake, so nothing is ever dispatched.
/// </summary>
public sealed class VerifiedRefusalDataTests
{
    private const string ButtonName = "Button";
    private const string YieldMessage = "user_active: human input 350 ms ago.";
    private const string LockMessage = "session_locked: Windows session is locked (source=wts).";

    private sealed class FakeSceneDriver : ISceneDriver
    {
        public SceneCapture Capture(int processId, string? title, int maximum, TimeSpan? timeBudget = null, TimeProvider? timeProvider = null)
        {
            WindowBounds bounds = new(0, 0, 800, 600);
            SceneElement button = new(
                "e1", "uia", "Button", ButtonName, null, true, true, false, null, bounds, ["activate"],
                new WindowIdentity(processId, 42, bounds), new ElementLocator(Name: ButtonName), "id-e1");
            return new SceneCapture(
                [new WindowDescriptor(processId, 42, "App", "app", true, 0, 0, 800, 600)], [button], false, "uia");
        }

        public OperationResult Act(SceneElement node, SceneAction action, IReadOnlyList<SceneElement> additional, Action beforeDispatch)
        {
            if (!action.BackgroundOnly)
            {
                return OperationResult.Failure("the refusal must come before the dispatch");
            }
            beforeDispatch();
            return OperationResult.Ok();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Act_verified_refusals_carry_data(bool locked)
    {
        (SceneStore store, Func<int> reads) = Arrange(locked);
        SceneStore.Entry entry = VerifiedSceneTool.Capture(store, Environment.ProcessId, title: null);
        SceneAction request = new(entry.Id, "e1", "activate", Expectation(), TimeoutMs: 1);

        string json = await VerifiedSceneTool.Execute(store, request, TestContext.Current.CancellationToken);

        AssertRefusal(json, "message", locked);
        reads().Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_verified_steps_refusals_carry_data(bool locked)
    {
        (SceneStore store, Func<int> reads) = Arrange(locked);
        VerifiedBatchStep step = new(new ElementLocator(Name: ButtonName), "activate", Expectation(), TimeoutMs: 1);

        string json = await VerifiedBatchTool.RunVerifiedSteps(
            store, new SessionTarget(), [step], processId: Environment.ProcessId,
            cancellationToken: TestContext.Current.CancellationToken);

        AssertRefusal(json, locked ? "error" : "message", locked);
        reads().Should().Be(1);
    }

    [Fact]
    public async Task A_background_action_is_dispatched_while_a_person_is_active()
    {
        (SceneStore store, Func<int> reads) = Arrange(locked: false);
        SceneStore.Entry entry = VerifiedSceneTool.Capture(store, Environment.ProcessId, title: null);
        SceneAction request = new(entry.Id, "e1", "activate", Expectation(), TimeoutMs: 1, BackgroundOnly: true);
        VerifiedBatchStep step = new(new ElementLocator(Name: ButtonName), "activate", Expectation(), TimeoutMs: 1);

        string single = await VerifiedSceneTool.Execute(store, request, TestContext.Current.CancellationToken);
        string batch = await VerifiedBatchTool.RunVerifiedSteps(
            store, new SessionTarget(), [step], processId: Environment.ProcessId, backgroundOnly: true,
            cancellationToken: TestContext.Current.CancellationToken);

        // Only the dispatch matters here: the fake desktop has no window to confirm the result on.
        using JsonDocument one = JsonDocument.Parse(single);
        one.RootElement.GetProperty("dispatched").GetBoolean().Should().BeTrue(single);
        using JsonDocument steps = JsonDocument.Parse(batch);
        steps.RootElement.GetProperty("results")[0].GetProperty("dispatched").GetBoolean().Should().BeTrue(batch);
        reads().Should().Be(0);
    }

    private static SceneExpectation Expectation() => new("exists", Locator: new ElementLocator(Name: ButtonName));

    private static (SceneStore Store, Func<int> Reads) Arrange(bool locked)
    {
        SceneServices baseline = SceneServices.Default;
        int reads = 0;
        SceneServices services = new(
            new FakeSceneDriver(), baseline.Windows, baseline.ManagedState, baseline.ElementState,
            baseline.WebView2, baseline.Capture, baseline.Invoker, baseline.VisualDiffer, baseline.Ocr,
            baseline.Profiles, new SessionMemory())
        {
            EvaluateSessionLock = () =>
            {
                reads += locked ? 1 : 0;
                return locked ? new SessionLockRefusal(LockMessage, UserActivityMonitor.SessionLockSourceWts) : null;
            },
            EvaluateYield = () =>
            {
                reads++;
                return new YieldRefusal(YieldMessage, 350, 5_000);
            },
        };
        return (new SceneStore(services), () => reads);
    }

    private static void AssertRefusal(string json, string textMember, bool locked)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        root.GetProperty(textMember).GetString().Should().Be(locked ? LockMessage : YieldMessage);
        JsonElement data = root.GetProperty("data");
        if (locked)
        {
            data.GetProperty("code").GetString().Should().Be(UserActivityPolicy.SessionLockedCode);
            data.GetProperty("source").GetString().Should().Be(UserActivityMonitor.SessionLockSourceWts);
            return;
        }
        data.GetProperty("code").GetString().Should().Be(UserActivityPolicy.UserActiveCode);
        data.GetProperty("humanIdleMs").GetInt64().Should().Be(350);
        data.GetProperty("retryAfterMs").GetInt32().Should().Be(4_650);
        data.GetProperty("suggestedTool").GetString().Should().Be("wait_for_user_idle");
        data.GetProperty("suggestedArgs").GetProperty("idleMs").GetInt32().Should().Be(5_000);
    }
}
