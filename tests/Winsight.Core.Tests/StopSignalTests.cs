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
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>Every test uses its own flag file: the real one is never written.</summary>
[Collection("DesktopInputLease")]
public sealed class StopSignalTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
    private readonly StopSignal _signal;

    public StopSignalTests()
    {
        _signal = new StopSignal(Path.Combine(_directory, "state", "stop"));
        StopSignal.Replace(_signal);
    }

    public void Dispose()
    {
        StopSignal.Replace(null);
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Set_and_clear_are_idempotent_and_a_second_stop_keeps_the_time()
    {
        _signal.Clear();
        _signal.Read().Should().Be(new StopReading(false, null));

        _signal.Set();
        DateTime? since = _signal.Read().SinceUtc;
        _signal.Set();

        _signal.Read().Should().Be(new StopReading(true, since));
        since.Should().NotBeNull();
        _signal.Clear();
        _signal.Clear();
        _signal.Read().Stopped.Should().BeFalse();
    }

    [Fact]
    public void A_flag_that_cannot_be_checked_means_stopped()
    {
        StopSignal unreadable = new(_signal.FilePath, _ => throw new UnauthorizedAccessException());

        unreadable.Read().Stopped.Should().BeTrue();
    }

    [Fact]
    public void The_session_gate_refuses_with_its_own_code()
    {
        _signal.Set();

        SessionLockRefusal refusal = UserActivityPolicy.EvaluateSessionLock()!;
        OperationResult result = UserActivityRefusals.ToResult(refusal);

        refusal.Code.Should().Be("stopped_by_user");
        refusal.Message.Should().StartWith("stopped_by_user: the person stopped Winsight at ")
            .And.EndWith("Nothing was sent. Do not retry; tell the user and wait.")
            .And.NotContain("--resume");
        System.Text.Json.JsonSerializer.Serialize(result.Data).Should()
            .Contain("\"code\":\"stopped_by_user\"").And.Contain("\"retryable\":false").And.NotContain("suggestedTool");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Both_desktop_leases_refuse(bool sendsInput)
    {
        _signal.Set();

        Action acquire = () =>
        {
            using DesktopInputLease lease = sendsInput
                ? DesktopInputLease.Acquire()
                : DesktopInputLease.AcquireWithoutInput();
        };

        acquire.Should().Throw<InvalidOperationException>().WithMessage("stopped_by_user:*");
    }

    [Fact]
    public void A_stop_ends_a_batch_even_when_it_runs_past_errors()
    {
        FakeStepWaits waits = new();
        waits.Result = () =>
        {
            _signal.Set();
            return OperationResult.Ok();
        };
        BatchStep wait = new("wait", ProcessId: 1, AutomationId: "X", Condition: "exists");

        BatchResult result = FakeStepWaits.Runner(waits).Run(
            [wait, wait, wait], null, stopOnError: false, cancellationToken: TestContext.Current.CancellationToken);

        waits.Calls.Should().ContainSingle();
        result.Success.Should().BeFalse();
        result.Steps.Select(step => step.Success).Should().Equal(true, false);
        result.FailedAtIndex.Should().Be(1);
        result.Steps[1].Error.Should().StartWith("stopped_by_user:");
    }

    [Fact]
    public void Typing_stops_at_the_next_stroke_and_says_how_much_was_sent()
    {
        int sent = 0;

        string? stopped = TextTyper.Send(
            TextTyper.Plan("abcdef"),
            () => true,
            _ =>
            {
                if (++sent == 2)
                {
                    _signal.Set();
                }
            });

        sent.Should().Be(2);
        stopped.Should().StartWith("stopped_by_user:").And.Contain("after 2 of 6 keystrokes");
    }

    [Fact]
    public void The_keyboard_fallback_stops_too()
    {
        int sent = KeyboardFallback.Send("abcdef", () => true, _ => _signal.Set());

        sent.Should().Be(1);
    }
}
