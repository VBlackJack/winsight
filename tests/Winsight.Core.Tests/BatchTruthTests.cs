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

using System.Runtime.InteropServices;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class BatchTruthTests
{
    private const string YieldMessage = "user_active: human input 350 ms ago.";
    private const string LockMessage = "session_locked: Windows session is locked (source=wts).";

    private static readonly BatchStep Hover = new("hover_point", ProcessId: 1, X: 1, Y: 1);

    [Fact]
    public void A_user_active_step_carries_the_numbers_to_retry_with()
    {
        StepResult step = Run(new FakeStepWaits(), userActive: new YieldRefusal(YieldMessage, 350, 5_000), Hover)
            .Steps[0];

        step.Error.Should().Be(YieldMessage);
        JsonElement data = JsonSerializer.SerializeToElement(step.Data);
        data.GetProperty("code").GetString().Should().Be("user_active");
        data.GetProperty("humanIdleMs").GetInt64().Should().Be(350);
        data.GetProperty("retryAfterMs").GetInt32().Should().Be(4_650);
        data.GetProperty("suggestedTool").GetString().Should().Be("wait_for_user_idle");
        data.GetProperty("suggestedArgs").GetProperty("idleMs").GetInt32().Should().Be(5_000);
    }

    [Fact]
    public void A_locked_session_step_names_its_source()
    {
        StepResult step = Run(new FakeStepWaits(), locked: new SessionLockRefusal(LockMessage, "wts"), Hover)
            .Steps[0];

        step.Error.Should().Be(LockMessage);
        JsonElement data = JsonSerializer.SerializeToElement(step.Data);
        data.GetProperty("code").GetString().Should().Be("session_locked");
        data.GetProperty("source").GetString().Should().Be("wts");
    }

    [Fact]
    public void A_failed_reference_capture_keeps_the_journal()
    {
        FakeStepWaits waits = new() { Reference = () => throw Marshal.GetExceptionForHR(unchecked((int)0x80004005))! };

        BatchResult result = Run(waits, Hover, new BatchStep("wait_visual_change", ProcessId: 1));

        result.Steps.Should().HaveCount(2);
        result.Success.Should().BeTrue();
    }

    [Fact]
    public void A_child_count_wait_without_a_count_is_refused_before_it_runs()
    {
        FakeStepWaits waits = new();

        BatchResult result = Run(
            waits, new BatchStep("wait", ProcessId: 1, Name: "Sessions", Condition: "child_count"));

        result.Steps[0].Error.Should().Contain("expectedCount");
        waits.Calls.Should().BeEmpty();
    }

    private static BatchResult Run(IStepWaits waits, params BatchStep[] steps) =>
        Run(waits, null, null, steps);

    private static BatchResult Run(IStepWaits waits, YieldRefusal userActive, params BatchStep[] steps) =>
        Run(waits, null, userActive, steps);

    private static BatchResult Run(IStepWaits waits, SessionLockRefusal locked, params BatchStep[] steps) =>
        Run(waits, locked, null, steps);

    private static BatchResult Run(
        IStepWaits waits, SessionLockRefusal? locked, YieldRefusal? userActive, BatchStep[] steps) =>
        new StepRunner(
                new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), new WindowCapture(),
                new QuietForeground(), waits, () => locked, () => userActive)
            .Run(steps, null, true, cancellationToken: TestContext.Current.CancellationToken);

    private sealed class QuietForeground : IForegroundReader
    {
        public ForegroundSample Read() => default;

        public bool Exists(long handle) => true;
    }
}
