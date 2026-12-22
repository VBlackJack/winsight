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

using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Orchestration;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class HoverStepBudgetTests
{
    private static readonly BatchStep Hover =
        new("hover", ProcessId: 1, AutomationId: "X", ExpectedTooltipText: "tip", TimeoutMs: 8_000);

    [Fact]
    public void A_tooltip_wait_is_clamped_to_the_remaining_budget_and_says_so()
    {
        FakeStepWaits waits = new()
        {
            Result = () => OperationResult.FailureWith("no tooltip.", new HoverResult(1, 1, null)),
        };

        BatchResult result = FakeStepWaits.Runner(waits).Run(
            [Hover], null, true, maxDurationMs: 500, cancellationToken: TestContext.Current.CancellationToken);

        waits.MaxWaitMs.Should().BeInRange(1, 500);
        result.TimedOut.Should().BeTrue();
        result.Steps[0].Error.Should().Contain("batch budget");
    }

    [Fact]
    public void A_shortened_hover_that_saw_no_tooltip_is_not_a_success()
    {
        FakeStepWaits waits = new() { Result = () => OperationResult.OkWith(new HoverResult(1, 1, null)) };

        BatchResult result = FakeStepWaits.Runner(waits).Run(
            [Hover with { ExpectedTooltipText = null }], null, true, maxDurationMs: 500,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Steps[0].Success.Should().BeFalse();
    }

    [Fact]
    public void The_tooltip_wait_receives_the_batch_cancellation()
    {
        using CancellationTokenSource client = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        FakeStepWaits waits = new();

        FakeStepWaits.Runner(waits).Run([Hover], null, true, cancellationToken: client.Token);

        waits.HoverToken.Should().Be(client.Token);
    }
}
