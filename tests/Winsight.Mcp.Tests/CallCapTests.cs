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
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Winsight.Core.Modules.VisualRegression;
using Winsight.Mcp.Serialization;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>WINSIGHT_MAX_CALL_MS: a call answers before the client gives up on it.</summary>
public sealed class CallCapTests
{
    private const int CapMs = 1_000;
    private const int RequestedMs = 5_000;

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("0", null)]
    [InlineData("999", null)]
    [InlineData("soon", null)]
    [InlineData("1000", 1000)]
    [InlineData("45000", 45000)]
    public void Only_a_value_of_a_second_or_more_caps_calls(string? raw, int? expected)
    {
        CallCapPolicy.Parse(raw).Should().Be(expected);
    }

    public static TheoryData<object> TimedOutPayloads() => new()
    {
        new VisualWaitResult("change", false, CapMs, 2, 1, 1, 0, new WindowRegion(0, 0, 1, 1)),
        new UserIdleWaitResult(
            false, CapMs, 3_000, new UserActivitySnapshot(0, "human", 0, null, false, null, false, null!)),
    };

    [Theory]
    [MemberData(nameof(TimedOutPayloads))]
    public void A_wait_cut_by_the_cap_is_not_reported_as_timed_out(object payload)
    {
        OperationResult reported = CallCapPolicy.Report(
            OperationResult.FailureWith("timed_out: no change.", payload), CapMs, RequestedMs);

        reported.Error.Should().StartWith("call_capped: ");
    }

    [Fact]
    public void Wait_for_element_stops_at_the_cap()
    {
        using CapScope cap = new(CapMs);
        ElementWaiter waiter = new((_, _) => new ElementWaiter.PollResult(false, 0, null));

        string json = ElementStateTool.WaitForElement(
            waiter, new SessionTarget(), "exists", name: "x", timeoutMs: RequestedMs, processId: 4,
            cancellationToken: TestContext.Current.CancellationToken);

        AssertCapped(json);
    }

    [Fact]
    public async Task Wait_any_stops_at_the_cap()
    {
        using CapScope cap = new(CapMs);

        string json = await WaitAnyTool.WaitAny(
            new SceneStore(), new SessionTarget(),
            [new WaitAnyBranch("window_open", WindowTitle: "never")],
            timeoutMs: RequestedMs, processId: 4, cancellationToken: TestContext.Current.CancellationToken);

        AssertCapped(json);
    }

    [Fact]
    public void Run_steps_takes_the_cap_as_its_default_budget()
    {
        using CapScope cap = new(CapMs);
        RecordingWaits waits = new();
        StepRunner runner = new(
            new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), new WindowCapture(),
            NativeForegroundReader.Instance, waits);

        RunStepsTool.RunSteps(
            runner, new DiagnosticsObserver(), new SessionTarget(),
            [new BatchStep("wait", ProcessId: 4, Name: "x", Condition: "exists", TimeoutMs: RequestedMs)],
            cancellationToken: TestContext.Current.CancellationToken);

        waits.MaxWaitMs.Should().BeInRange(1, CapMs);
    }

    private static void AssertCapped(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("error").GetString().Should().StartWith("call_capped: ");
        JsonElement data = document.RootElement.GetProperty("data");
        data.GetProperty("code").GetString().Should().Be("call_capped");
        data.GetProperty("requestedMs").GetInt32().Should().Be(RequestedMs);
        data.GetProperty("retryable").GetBoolean().Should().BeTrue();
        data.GetProperty("waitedMs").GetInt64().Should().BeLessThan(RequestedMs);
    }

    private sealed class CapScope : IDisposable
    {
        private readonly string? _before = Environment.GetEnvironmentVariable(CallCapPolicy.MaxCallVariable);

        public CapScope(int capMs) => Environment.SetEnvironmentVariable(
            CallCapPolicy.MaxCallVariable, capMs.ToString(System.Globalization.CultureInfo.InvariantCulture));

        public void Dispose() => Environment.SetEnvironmentVariable(CallCapPolicy.MaxCallVariable, _before);
    }

    private sealed class RecordingWaits : IStepWaits
    {
        public int? MaxWaitMs { get; private set; }

        public OperationResult Element(
            int processId, BatchStep step, ElementLocator locator, WaitCondition condition, int? maxWaitMs,
            CancellationToken cancellationToken)
        {
            MaxWaitMs = maxWaitMs;
            return OperationResult.Ok();
        }

        public OperationResult VisualChange(
            int processId, BatchStep step, VisualWaitOptions options, System.Drawing.Bitmap? reference,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public OperationResult VisualStable(
            int processId, BatchStep step, VisualWaitOptions options,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public OperationResult Hover(
            int processId, BatchStep step, ElementLocator locator, int? maxWaitMs,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public System.Drawing.Bitmap CaptureReference(int processId, BatchStep wait) =>
            throw new NotSupportedException();

        public OperationResult HoverPoint(int processId, BatchStep step, bool windowRelative, WindowIdentity? expectedWindow) =>
            throw new NotSupportedException();
    }
}
