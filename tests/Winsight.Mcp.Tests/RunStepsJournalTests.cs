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
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Mcp.Serialization;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class RunStepsJournalTests
{
    private const string Secret = "hunter2-secret";
    private const int SystemProcessId = 4;

    private static readonly BatchStep Wait =
        new("wait", ProcessId: SystemProcessId, AutomationId: "X", Condition: "exists", Label: "ready");

    private static string Run(
        ScriptedWaits waits,
        SessionMemory memory,
        CancellationToken token,
        IReadOnlyList<BatchStep>? steps = null,
        int? processId = null,
        bool stopOnError = true,
        bool captureExceptions = false,
        int? maxDurationMs = null,
        bool dryRun = false,
        bool traceRun = false) =>
        RunStepsTool.RunSteps(
            waits.Runner(), new DiagnosticsObserver(), new SessionTarget(), steps ?? [Wait, Wait], processId,
            stopOnError, captureExceptions, maxDurationMs, dryRun, traceRun,
            cancellationToken: token, memory: memory);

    private static LastBatch Last(SessionMemory memory) => memory.Snapshot(null).LastBatch!;

    /// <summary>Waits that cancel the caller during the given call.</summary>
    private static ScriptedWaits CancellingAt(int call, CancellationTokenSource cancel) => new()
    {
        Script = (number, token) =>
        {
            if (number == call)
            {
                cancel.Cancel();
                token.ThrowIfCancellationRequested();
            }
            return OperationResult.Ok();
        },
    };

    [Fact]
    public void A_completed_batch_is_remembered()
    {
        SessionMemory memory = new();

        Run(new ScriptedWaits(), memory, TestContext.Current.CancellationToken);

        LastBatch batch = Last(memory);
        batch.ToolName.Should().Be("run_steps");
        batch.Outcome.Should().Be(BatchOutcome.Completed);
        batch.Completed.Should().Be(2);
        batch.Total.Should().Be(2);
        batch.FinishedAtUtc.Should().NotBeNull();
        batch.Steps.Should().HaveCount(2);
        batch.Steps[0].Should().Be(new LastBatchStep(0, "wait", "ready", true, null));
    }

    [Fact]
    public void A_failed_batch_keeps_failure_codes_but_no_message_value_or_typed_text()
    {
        SessionMemory memory = new();
        ScriptedWaits waits = new()
        {
            Script = (number, _) => number switch
            {
                1 => OperationResult.FailureWith($"Assertion failed: value is {Secret}", new { value = Secret }),
                2 => OperationResult.FailureWith(Secret, new { code = "policy_denied", value = Secret }),
                3 => OperationResult.Failure($"user_active: {Secret}"),
                _ => OperationResult.FailureWith(Secret, new { code = Secret }),
            },
        };
        BatchStep step = Wait with { Text = Secret, ItemName = Secret, ExpectedValue = Secret };

        Run(waits, memory, TestContext.Current.CancellationToken, [step, step, step, step], stopOnError: false);

        LastBatch batch = Last(memory);
        batch.Outcome.Should().Be(BatchOutcome.Failed);
        batch.FailedAtIndex.Should().Be(0);
        batch.Steps.Select(s => s.Code).Should().Equal(null, "policy_denied", "user_active", null);
        JsonSerializer.Serialize(memory.Snapshot(null), JsonOptions.Default).Should().NotContain(Secret);
    }

    [Fact]
    public void A_batch_out_of_budget_is_remembered_as_timed_out()
    {
        const int BudgetMs = 10;
        SessionMemory memory = new();
        ScriptedWaits waits = new()
        {
            Script = (_, _) =>
            {
                Thread.Sleep(BudgetMs * 3);
                return OperationResult.Ok();
            },
        };

        Run(waits, memory, TestContext.Current.CancellationToken, maxDurationMs: BudgetMs);

        Last(memory).Outcome.Should().Be(BatchOutcome.TimedOut);
        Last(memory).Completed.Should().Be(1);
    }

    [Fact]
    public void A_running_batch_is_visible_while_it_runs()
    {
        SessionMemory memory = new();
        LastBatch? during = null;
        ScriptedWaits waits = new()
        {
            Script = (_, _) =>
            {
                during = Last(memory);
                return OperationResult.Ok();
            },
        };

        Run(waits, memory, TestContext.Current.CancellationToken, processId: SystemProcessId);

        during!.Outcome.Should().Be(BatchOutcome.Running);
        during.ProcessId.Should().Be(SystemProcessId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_running_batch_shows_the_steps_done_and_the_one_in_progress(bool replayed)
    {
        using TraceDirectory traces = new();
        SessionMemory memory = new();
        LastBatch? during = null;
        ScriptedWaits waits = new()
        {
            Script = (number, _) =>
            {
                if (number == 2)
                {
                    during = Last(memory);
                }
                return OperationResult.Ok();
            },
        };

        if (replayed)
        {
            string json = Run(new ScriptedWaits(), new SessionMemory(), TestContext.Current.CancellationToken, traceRun: true);
            using JsonDocument recorded = JsonDocument.Parse(json);
            RunStepsTool.ReplaySteps(
                waits.Runner(), new DiagnosticsObserver(), new SessionTarget(),
                recorded.RootElement.GetProperty("tracePath").GetString()!, dryRun: false,
                cancellationToken: TestContext.Current.CancellationToken, memory: memory);
        }
        else
        {
            Run(waits, memory, TestContext.Current.CancellationToken);
        }

        during!.Outcome.Should().Be(BatchOutcome.Running);
        during.FinishedAtUtc.Should().BeNull();
        during.Completed.Should().Be(1);
        during.Steps.Should().ContainSingle().Which.Index.Should().Be(0);
        during.CurrentIndex.Should().Be(1);
        Last(memory).Steps.Select(s => s.Index).Should().Equal(0, 1);
        Last(memory).CurrentIndex.Should().BeNull();
    }

    [Fact]
    public void An_exception_that_leaves_the_runner_keeps_the_steps_that_ran()
    {
        SessionMemory memory = new();
        int reads = 0;
        // The first read is the baseline; the second comes before the click, which never runs.
        ScriptedWaits waits = new()
        {
            OnForegroundRead = () =>
            {
                if (++reads == 2)
                {
                    throw new InvalidOperationException("no foreground");
                }
            },
        };
        BatchStep click = new("click", ProcessId: SystemProcessId, AutomationId: "X");

        Run(waits, memory, TestContext.Current.CancellationToken, [Wait, click]);

        LastBatch batch = Last(memory);
        batch.Outcome.Should().Be(BatchOutcome.Failed);
        batch.Completed.Should().Be(1);
        batch.Steps.Should().ContainSingle();
        batch.CurrentIndex.Should().BeNull();
    }

    [Fact]
    public void Clearing_the_memory_during_a_batch_keeps_it_cleared()
    {
        SessionMemory memory = new();
        ScriptedWaits waits = new()
        {
            Script = (_, _) =>
            {
                memory.Clear();
                return OperationResult.Ok();
            },
        };

        Run(waits, memory, TestContext.Current.CancellationToken);

        memory.Snapshot(null).LastBatch.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cancelled_batch_is_remembered(bool captureExceptions)
    {
        SessionMemory memory = new();
        using CancellationTokenSource cancel = new();

        // The exception session needs a .NET process; the test host is one.
        Action run = () => Run(
            CancellingAt(2, cancel), memory, cancel.Token,
            processId: Environment.ProcessId, captureExceptions: captureExceptions);

        run.Should().Throw<OperationCanceledException>();
        LastBatch batch = Last(memory);
        batch.Outcome.Should().Be(BatchOutcome.Cancelled);
        batch.InterruptedAtIndex.Should().Be(1);
        batch.Completed.Should().Be(1);
        batch.Steps.Should().ContainSingle();
    }

    [Fact]
    public void A_dry_run_does_not_hide_the_last_real_batch()
    {
        SessionMemory memory = new();
        Run(new ScriptedWaits(), memory, TestContext.Current.CancellationToken);
        LastBatch real = Last(memory);

        Run(new ScriptedWaits(), memory, TestContext.Current.CancellationToken, [Wait], dryRun: true);

        Last(memory).Should().BeSameAs(real);
    }

    [Fact]
    public void A_cancelled_batch_writes_a_replay_file_that_replay_steps_reads()
    {
        using TraceDirectory traces = new();
        SessionMemory memory = new();
        using CancellationTokenSource cancel = new();

        Action run = () => Run(CancellingAt(2, cancel), memory, cancel.Token, traceRun: true);

        run.Should().Throw<OperationCanceledException>();
        string path = Last(memory).TracePath!;
        Path.GetDirectoryName(path).Should().Be(Path.GetFullPath(traces.Path));
        using (JsonDocument replay = JsonDocument.Parse(File.ReadAllText(path)))
        {
            replay.RootElement.GetProperty("result").GetProperty("cancelled").GetBoolean().Should().BeTrue();
        }

        string json = RunStepsTool.ReplaySteps(
            new ScriptedWaits().Runner(), new DiagnosticsObserver(), new SessionTarget(), path, dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken, memory: memory);

        using JsonDocument result = JsonDocument.Parse(json);
        result.RootElement.GetProperty("success").GetBoolean().Should().BeTrue();
        result.RootElement.TryGetProperty("cancelled", out _).Should().BeFalse();
        Last(memory).ToolName.Should().Be("replay_steps");
    }

    [Fact]
    public async Task The_server_hands_the_tools_its_session_memory_without_showing_it_in_the_schema()
    {
        ScriptedWaits waits = new();
        await using InMemoryServer server = await InMemoryServer.StartAsync(
            services => services.AddSingleton(waits.Runner()));

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        foreach (string name in new[] { "run_steps", "replay_steps" })
        {
            tools.Single(t => t.Name == name).ProtocolTool.InputSchema.GetProperty("properties")
                .TryGetProperty("memory", out _).Should().BeFalse();
        }

        await server.CallAsync(
            "run_steps",
            """{ "steps": [ { "action": "wait", "processId": 4, "automationId": "X", "condition": "exists" } ] }""");
        CallToolResult state = await server.CallAsync("get_session_memory", "{}");

        state.Content.OfType<TextContentBlock>().Single().Text.Should().Contain("\"lastBatch\":{\"toolName\":\"run_steps\"");
    }
}
