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

using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Winsight.Core.Modules.VisualRegression;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>
/// captureId on run_steps point steps. Only dry runs and the faked hover reach
/// the point, so nothing is ever sent to the desktop.
/// </summary>
public sealed class StepRunnerCaptureTests
{
    private const int ProcessId = 4321;
    private const long Handle = 0x1234;
    private const int ShortWaitMs = 100;
    private const int SmallBudgetMs = 500;
    private const int PastBudgetMs = SmallBudgetMs + 200;

    private readonly FakeProbe _probe = new()
    {
        State = new CaptureWindowState(ProcessId, DateTime.UnixEpoch, new WindowBounds(100, 50, 800, 600), "Sample"),
    };

    private readonly FakeStepWaits _waits = new();

    [Theory]
    [InlineData("click_point")]
    [InlineData("scroll_point")]
    [InlineData("hover_point")]
    public void A_dry_run_translates_the_image_pixel(string action)
    {
        (CaptureStore store, string id) = Remembered();

        StepResult result = Run(store, Point(action, id), dryRun: true);

        result.Success.Should().BeTrue(result.Error);
        JsonElement data = Data(result);
        data.GetProperty("x").GetInt32().Should().Be(201);
        data.GetProperty("y").GetInt32().Should().Be(101);
        data.GetProperty("captureId").GetString().Should().Be(id);
    }

    [Theory]
    [InlineData("click_point")]
    [InlineData("scroll_point")]
    [InlineData("hover_point")]
    public void An_unknown_capture_id_fails_the_step(string action)
    {
        (CaptureStore store, _) = Remembered();

        StepResult result = Run(store, Point(action, "nope"), dryRun: true);

        result.Error.Should().StartWith("capture_unknown:");
        Data(result).GetProperty("code").GetString().Should().Be("capture_unknown");
    }

    [Fact]
    public void A_stale_capture_an_outside_pixel_and_screen_coordinates_are_refused()
    {
        (CaptureStore store, string id) = Remembered();

        Run(store, Point("click_point", id) with { X = 400 }, dryRun: true)
            .Error.Should().StartWith("point_out_of_bounds:");
        Run(store, Point("click_point", id) with { CoordinateSpace = "screen" }, dryRun: true)
            .Error.Should().Contain("coordinateSpace=screen");
        _probe.State = null;
        Run(store, Point("click_point", id), dryRun: true).Error.Should().StartWith("capture_stale:");
    }

    [Fact]
    public void A_hover_goes_to_the_translated_point_of_the_captured_window_as_it_is_when_the_step_runs()
    {
        (CaptureStore store, string id) = Remembered();
        WindowBounds moved = new(300, 200, 800, 600);
        // The step before moves the window.
        _waits.Result = () =>
        {
            _probe.State = _probe.State! with { Bounds = moved };
            return OperationResult.Ok();
        };
        BatchStep wait = new("wait", ProcessId: ProcessId, AutomationId: "a", Condition: "exists");

        BatchResult batch = FakeStepWaits.Runner(_waits, store).Run(
            [wait, Point("hover_point", id)], defaultProcessId: null, stopOnError: true,
            cancellationToken: TestContext.Current.CancellationToken);

        batch.Success.Should().BeTrue(batch.Steps[^1].Error);
        (_waits.Hovered!.X, _waits.Hovered.Y).Should().Be((201, 101));
        _waits.HoveredWindow.Should().Be(new WindowIdentity(ProcessId, Handle, moved));
    }

    [Fact]
    public void A_screenshot_step_refuses_a_scale_outside_the_range()
    {
        BatchStep step = new("screenshot", ProcessId: ProcessId, OutputPath: "shot.png", Scale: 2);

        Run(null, step, dryRun: true).Error.Should().Contain("scale must be between");
    }

    [Theory]
    [InlineData(0, 0, 0, 10)]
    [InlineData(0, 0, 10, -1)]
    [InlineData(-1, 0, 10, 10)]
    [InlineData(0, -1, 10, 10)]
    public void A_screenshot_step_refuses_an_impossible_region_in_a_dry_run(int x, int y, int width, int height)
    {
        BatchStep step = new(
            "screenshot", ProcessId: ProcessId, OutputPath: "shot.png", Region: new WindowRegion(x, y, width, height));

        Run(null, step, dryRun: true).Error.Should().StartWith("screenshot step: region");
    }

    [Fact]
    public void A_step_before_a_visual_wait_is_not_sent_when_its_window_cannot_be_pictured()
    {
        _waits.Reference = () => throw new TargetNotRespondingException(Handle, ProcessId, "it cannot be captured");

        StepResult result = RunBeforeVisualWait(ShortWaitMs).Steps[^1];

        result.Error.Should().Contain("not sent").And.Contain("target_not_responding:");
        Data(result).GetProperty("code").GetString().Should().Be("target_not_responding");
        _waits.Calls.Should().NotContain("hover_point");
    }

    [Fact]
    public void A_picture_that_cannot_be_taken_keeps_the_journal_of_the_steps_before_it()
    {
        _waits.Reference = () => throw new TargetNotRespondingException(Handle, ProcessId, "it cannot be captured");

        BatchResult batch = RunBeforeVisualWait(ShortWaitMs);

        batch.Steps.Select(step => step.Success).Should().Equal(true, false);
        batch.FailedAtIndex.Should().Be(1);
        _waits.Calls.Should().Equal("wait");
    }

    [Fact]
    public void A_window_that_answers_at_the_second_try_lets_the_action_go()
    {
        int tries = 0;
        _waits.Reference = () => ++tries == 1 ? throw Silent() : new Bitmap(1, 1);

        BatchResult batch = RunBeforeVisualWait();

        batch.Success.Should().BeTrue(batch.Steps[^1].Error);
        tries.Should().Be(2);
        _waits.Calls.Should().Equal("wait", "hover_point", "wait_visual_change");
    }

    [Fact]
    public void A_picture_is_asked_for_again_until_the_time_of_its_wait_is_over()
    {
        int tries = 0;
        _waits.Reference = () =>
        {
            tries++;
            throw Silent();
        };

        // Long enough for a second try however slow the first one is.
        BatchResult batch = RunBeforeVisualWait(waitTimeoutMs: 2000);

        batch.Success.Should().BeFalse();
        tries.Should().BeGreaterThan(1);
        _waits.Calls.Should().Equal("wait");
    }

    [Fact]
    public void The_batch_budget_bounds_the_patience_for_a_picture()
    {
        _waits.Reference = () => throw Silent();
        Stopwatch elapsed = Stopwatch.StartNew();

        BatchResult batch = RunBeforeVisualWait(VisualWaitOptions.MaxTimeoutMs, maxDurationMs: 200);

        elapsed.ElapsedMilliseconds.Should().BeLessThan(VisualWaitOptions.DefaultTimeoutMs);
        batch.Success.Should().BeFalse();
        _waits.Calls.Should().NotContain("hover_point");
    }

    [Fact]
    public void Cancelling_ends_the_wait_for_a_picture()
    {
        using CancellationTokenSource cancellation = new();
        int tries = 0;
        _waits.Reference = () =>
        {
            tries++;
            cancellation.Cancel();
            throw Silent();
        };

        Action run = () => RunBeforeVisualWait(cancellationToken: cancellation.Token);

        run.Should().Throw<BatchCanceledException>();
        tries.Should().Be(1);
        _waits.Calls.Should().Equal("wait");
    }

    [Fact]
    public void A_foreground_taken_while_waiting_for_a_picture_stops_the_action()
    {
        MovingForeground foreground = new();
        _waits.Reference = () =>
        {
            foreground.Current = new ForegroundSample(2, ProcessId + 2);
            return new Bitmap(1, 1);
        };
        StepRunner runner = new(
            new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), new WindowCapture(), foreground,
            _waits, () => null, () => null);

        BatchResult batch = runner.Run(
            [
                new BatchStep("hover_point", ProcessId: ProcessId, X: 10, Y: 10),
                new BatchStep("wait_visual_change", ProcessId: ProcessId),
            ],
            defaultProcessId: null, stopOnError: true, cancellationToken: TestContext.Current.CancellationToken);

        batch.ForegroundChanged.Should().BeTrue();
        _waits.Calls.Should().BeEmpty();
    }

    [Fact]
    public void A_cancellation_during_the_picture_sends_no_action()
    {
        using CancellationTokenSource cancellation = new();
        _waits.Reference = () =>
        {
            cancellation.Cancel();
            return new Bitmap(1, 1);
        };

        Action run = () => RunBeforeVisualWait(cancellationToken: cancellation.Token);

        run.Should().Throw<BatchCanceledException>();
        _waits.Calls.Should().Equal("wait");
    }

    [Fact]
    public void A_budget_spent_on_the_picture_sends_no_action()
    {
        _waits.Reference = () =>
        {
            Thread.Sleep(PastBudgetMs);
            return new Bitmap(1, 1);
        };

        BatchResult batch = RunBeforeVisualWait(maxDurationMs: SmallBudgetMs);

        batch.TimedOut.Should().BeTrue();
        _waits.Calls.Should().Equal("wait");
    }

    [Fact]
    public void A_stop_during_a_screenshot_step_leaves_the_existing_file()
    {
        string directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "saved.png");
        byte[] saved = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
        File.WriteAllBytes(path, saved);
        StopSignal stop = new(Path.Combine(directory, "stop"));
        StopSignal.Replace(stop);
        try
        {
            // The person stops Winsight while the window is printing.
            WindowCapture capture = new(
                (_, _) => true,
                (Graphics _, IntPtr _, out int win32Error) =>
                {
                    stop.Set();
                    win32Error = 0;
                    return true;
                },
                _ => new WindowBounds(0, 0, 64, 48),
                (_, _) => new IntPtr(Handle));
            StepRunner runner = new(
                new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), capture, new MovingForeground(),
                _waits, () => null, () => null);

            StepResult result = runner.Run(
                [new BatchStep("screenshot", ProcessId: ProcessId, OutputPath: path)],
                defaultProcessId: null, stopOnError: true,
                cancellationToken: TestContext.Current.CancellationToken).Steps[0];

            result.Success.Should().BeFalse();
            Data(result).GetProperty("code").GetString().Should().Be(UserActivityPolicy.StoppedByUserCode);
            File.ReadAllBytes(path).Should().Equal(saved);
        }
        finally
        {
            StopSignal.Replace(null);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static TargetNotRespondingException Silent() => new(Handle, ProcessId, "it cannot be captured");

    // A wait, then an action whose effect a visual wait is to observe.
    private BatchResult RunBeforeVisualWait(
        int? waitTimeoutMs = null, int? maxDurationMs = null, CancellationToken? cancellationToken = null) =>
        FakeStepWaits.Runner(_waits).Run(
            [
                new BatchStep("wait", ProcessId: ProcessId, AutomationId: "a", Condition: "exists"),
                new BatchStep("hover_point", ProcessId: ProcessId, X: 10, Y: 10),
                new BatchStep(
                    "wait_visual_change", ProcessId: ProcessId, TimeoutMs: waitTimeoutMs, PollIntervalMs: 20),
            ],
            defaultProcessId: null, stopOnError: true, maxDurationMs: maxDurationMs,
            cancellationToken: cancellationToken ?? TestContext.Current.CancellationToken);

    private static BatchStep Point(string action, string captureId) => new(
        action, ProcessId: ProcessId, X: 100, Y: 50, Delta: action == "scroll_point" ? 1 : null,
        CaptureId: captureId);

    private static JsonElement Data(StepResult result) =>
        JsonSerializer.SerializeToElement(result.Data, JsonSerializerOptions.Web);

    private StepResult Run(CaptureStore? store, BatchStep step, bool dryRun) =>
        FakeStepWaits.Runner(_waits, store).Run(
            [step], defaultProcessId: null, stopOnError: true, dryRun: dryRun,
            cancellationToken: TestContext.Current.CancellationToken).Steps[0];

    // The whole 800x600 window shown as a 400x300 image.
    private (CaptureStore Store, string Id) Remembered()
    {
        CaptureStore store = new(_probe);
        string id = store.Add(new ScreenshotResult(
            "shot.png", 400, 300, DateTime.UnixEpoch,
            new WindowIdentity(ProcessId, Handle, new WindowBounds(100, 50, 800, 600)),
            Scale: 0.5, Region: new WindowRegion(0, 0, 800, 600)));
        return (store, id);
    }

    private sealed class MovingForeground : IForegroundReader
    {
        public ForegroundSample Current { get; set; } = new(1, ProcessId + 1);

        public ForegroundSample Read() => Current;

        public bool Exists(long handle) => true;
    }

    private sealed class FakeProbe : ICaptureWindowProbe
    {
        public CaptureWindowState? State { get; set; }

        public CaptureWindowState? Read(long handle) => handle == Handle ? State : null;
    }
}
