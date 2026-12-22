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

public sealed class BatchCanceledJournalTests
{
    private static readonly BatchStep Wait =
        new("wait", ProcessId: 1, AutomationId: "X", Condition: "exists", Label: "first");

    [Fact]
    public void A_cancellation_between_steps_keeps_what_ran_and_names_no_interrupted_step()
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
            new[] { Wait, Wait }, null, stopOnError: true, cancellationToken: cancel.Token);

        BatchCanceledException thrown = run.Should().Throw<BatchCanceledException>().Which;
        thrown.InterruptedAtIndex.Should().BeNull();
        thrown.CancellationToken.Should().Be(cancel.Token);
        thrown.Partial.Cancelled.Should().BeTrue();
        thrown.Partial.Success.Should().BeFalse();
        thrown.Partial.Completed.Should().Be(1);
        thrown.Partial.Total.Should().Be(2);
        thrown.Partial.Steps.Should().ContainSingle().Which.Label.Should().Be("first");
    }

    [Fact]
    public void A_cancellation_during_a_step_names_that_step()
    {
        using CancellationTokenSource cancel = new();
        int calls = 0;
        FakeStepWaits waits = new()
        {
            Result = () =>
            {
                if (++calls == 2)
                {
                    cancel.Cancel();
                    cancel.Token.ThrowIfCancellationRequested();
                }
                return OperationResult.OkWith(true);
            },
        };

        Action run = () => FakeStepWaits.Runner(waits).Run(
            new[] { Wait, Wait, Wait }, null, stopOnError: true, cancellationToken: cancel.Token);

        BatchCanceledException thrown = run.Should().Throw<BatchCanceledException>().Which;
        thrown.InterruptedAtIndex.Should().Be(1);
        thrown.Partial.Steps.Should().ContainSingle();
    }

    [Fact]
    public void A_finished_batch_is_not_marked_cancelled()
    {
        BatchResult result = FakeStepWaits.Runner(new FakeStepWaits()).Run(
            new[] { Wait }, null, true, cancellationToken: TestContext.Current.CancellationToken);

        result.Cancelled.Should().BeNull();
    }
}
