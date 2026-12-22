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
using Winsight.Mcp.Serialization;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class LastBatchMemoryTests
{
    private const string Tool = "run_steps";

    private static LastBatchStep Step(int index, string action = "click", string? label = null) =>
        new(index, action, label, true, null);

    private static BatchOutcomeReport Report(LastBatchStep[] steps, string outcome = BatchOutcome.Completed) =>
        new(outcome, steps.Length, null, null, null, steps);

    [Fact]
    public void A_running_batch_is_visible()
    {
        SessionMemory memory = new();

        memory.BeginBatch(Tool, 4, 3);

        LastBatch batch = memory.Snapshot(null).LastBatch!;
        batch.Outcome.Should().Be(BatchOutcome.Running);
        batch.ToolName.Should().Be(Tool);
        batch.ProcessId.Should().Be(4);
        batch.Total.Should().Be(3);
        batch.FinishedAtUtc.Should().BeNull();
    }

    [Fact]
    public void An_older_batch_ending_last_does_not_hide_the_newer_one()
    {
        SessionMemory memory = new();
        long older = memory.BeginBatch("run_steps", 4, 1);
        long newer = memory.BeginBatch("replay_steps", 4, 1);

        memory.EndBatch(newer, Report([Step(0)]));
        memory.EndBatch(older, Report([Step(0)], BatchOutcome.Failed));

        LastBatch batch = memory.Snapshot(null).LastBatch!;
        batch.ToolName.Should().Be("replay_steps");
        batch.Outcome.Should().Be(BatchOutcome.Completed);
    }

    [Fact]
    public void A_newer_batch_ending_replaces_an_older_entry()
    {
        SessionMemory memory = new();
        long older = memory.BeginBatch("run_steps", 4, 1);
        long newer = memory.BeginBatch("replay_steps", 4, 1);

        memory.EndBatch(older, Report([Step(0)]));
        memory.Snapshot(null).LastBatch!.Outcome.Should().Be(BatchOutcome.Running);
        memory.EndBatch(newer, Report([Step(0)]));

        memory.Snapshot(null).LastBatch!.ToolName.Should().Be("replay_steps");
    }

    [Fact]
    public void Clear_forgets_the_batch_and_a_late_end_does_not_bring_it_back()
    {
        SessionMemory memory = new();
        long id = memory.BeginBatch(Tool, 4, 1);

        memory.Clear();
        memory.EndBatch(id, Report([Step(0)]));

        memory.Snapshot(null).LastBatch.Should().BeNull();
        JsonSerializer.Serialize(memory.Snapshot(null), JsonOptions.Default).Should().NotContain("lastBatch");
    }

    [Fact]
    public void Only_the_last_steps_are_kept_and_their_texts_are_cut()
    {
        SessionMemory memory = new();
        string text = new('a', SessionMemory.MaxBatchTextLength + 5);
        LastBatchStep[] steps = Enumerable.Range(0, SessionMemory.MaxBatchSteps + 3)
            .Select(i => Step(i, text, text))
            .ToArray();

        memory.EndBatch(memory.BeginBatch(Tool, 4, steps.Length), Report(steps));

        LastBatch batch = memory.Snapshot(null).LastBatch!;
        batch.Steps.Should().HaveCount(SessionMemory.MaxBatchSteps);
        batch.Steps[0].Index.Should().Be(3);
        batch.OmittedSteps.Should().Be(3);
        batch.Completed.Should().Be(steps.Length);
        batch.Steps[0].Action.Should().HaveLength(SessionMemory.MaxBatchTextLength);
        batch.Steps[0].Label.Should().HaveLength(SessionMemory.MaxBatchTextLength);
    }
}
