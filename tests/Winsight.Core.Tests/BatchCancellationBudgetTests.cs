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

using System.Drawing;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.VisualRegression;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class BatchCancellationBudgetTests
{
    private const int BudgetMs = 2_000;

    private static readonly BatchStep LongWait =
        new("wait", ProcessId: 1, AutomationId: "X", Condition: "exists", TimeoutMs: 120_000);

    [Fact]
    public void A_cancelled_batch_never_starts_another_step()
    {
        using CancellationTokenSource cancel = new();
        FakeStepWaits waits = new()
        {
            Result = () =>
            {
                cancel.Cancel();
                return OperationResult.OkWith(true);
            },
        };

        Action run = () => FakeStepWaits.Runner(waits).Run(
            new[] { LongWait, LongWait }, null, stopOnError: false, cancellationToken: cancel.Token);

        run.Should().Throw<OperationCanceledException>();
        waits.Calls.Should().ContainSingle();
    }

    [Fact]
    public void A_waiter_stops_polling_when_the_client_gives_up()
    {
        using CancellationTokenSource cancel = new();
        int polls = 0;
        ElementWaiter waiter = new((_, _) =>
        {
            polls++;
            cancel.Cancel();
            return new ElementWaiter.PollResult(false, 0, null);
        });

        Action wait = () => waiter.Wait(
            1, new ElementLocator(Name: "x"), WaitCondition.Exists, 500, 50, cancellationToken: cancel.Token);

        wait.Should().Throw<OperationCanceledException>();
        polls.Should().Be(1);
    }

    [Fact]
    public void A_visual_wait_stops_capturing_when_the_client_gives_up()
    {
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        using Bitmap reference = new(1, 1);
        int captures = 0;

        Action wait = () => VisualWaiter.RunChange(
            reference,
            () =>
            {
                captures++;
                return new Bitmap(1, 1);
            },
            (_, _) => new VisualDiffResult(true, 1, 1, 0, null, "same"),
            new VisualWaitOptions(200, 20),
            new WindowRegion(0, 0, 1, 1),
            new StopwatchClock(),
            cancel.Token);

        wait.Should().Throw<OperationCanceledException>();
        captures.Should().Be(0);
    }

    [Fact]
    public void A_wait_step_is_clamped_to_the_remaining_budget_and_says_so()
    {
        FakeStepWaits waits = new()
        {
            Result = () => OperationResult.FailureWith(
                "Condition 'Exists' not met.", new WaitOutcome("Exists", false, BudgetMs, 0, null)),
        };

        BatchResult result = FakeStepWaits.Runner(waits).Run(new[] { LongWait }, null, true, BudgetMs, cancellationToken: TestContext.Current.CancellationToken);

        waits.MaxWaitMs.Should().BeInRange(1, BudgetMs);
        result.TimedOut.Should().BeTrue();
        result.Steps[0].Error.Should().Contain("batch budget");
    }

    [Theory]
    [InlineData("wait_visual_change")]
    [InlineData("wait_visual_stable")]
    public void A_visual_step_is_clamped_to_the_remaining_budget(string action)
    {
        FakeStepWaits waits = new();

        FakeStepWaits.Runner(waits).Run(
            new[] { new BatchStep(action, ProcessId: 1, TimeoutMs: 60_000) }, null, true, BudgetMs, cancellationToken: TestContext.Current.CancellationToken);

        waits.VisualTimeoutMs.Should().BeInRange(1, BudgetMs);
    }

    [Fact]
    public void A_hover_hold_cut_by_the_budget_fails_the_step()
    {
        FakeStepWaits waits = new();

        BatchResult result = FakeStepWaits.Runner(waits).Run(
            new[] { new BatchStep("hover_point", ProcessId: 1, X: 1, Y: 1, HoldMs: 10_000) }, null, true, BudgetMs, cancellationToken: TestContext.Current.CancellationToken);

        waits.HoldMs.Should().BeInRange(0, BudgetMs);
        result.Steps[0].Success.Should().BeFalse();
        result.Steps[0].Error.Should().Contain("batch budget");
        result.TimedOut.Should().BeTrue();
    }

    [Fact]
    public void A_step_within_the_budget_is_left_alone()
    {
        FakeStepWaits waits = new();

        BatchResult result = FakeStepWaits.Runner(waits).Run(
            new[] { LongWait with { TimeoutMs = 500 } }, null, true, 60_000, cancellationToken: TestContext.Current.CancellationToken);

        waits.MaxWaitMs.Should().BeNull();
        result.Success.Should().BeTrue();
    }
}
