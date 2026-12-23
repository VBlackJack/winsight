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
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.VisualRegression;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>A window that does not answer is never asked to print itself, which would block for ever.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowCaptureProbeTests
{
    private const long Handle = 0x42;
    private const int ProcessId = 7;
    private const int ExpectedTimeoutMs = 5000;
    private const int ShortPollMs = 20;
    private const int BusyPolls = 2;
    private const int SlowPrintMs = 1999;
    private const string SolutionFile = "Winsight.slnx";
    private const string CaptureFile = "WindowCapture.cs";
    private static readonly WindowBounds Bounds = new(0, 0, 64, 48);

    private readonly List<(IntPtr Window, int TimeoutMs)> _probes = new();
    private int _printed;

    [Fact]
    public void A_frame_of_a_window_that_does_not_answer_fails_without_printing()
    {
        WindowCapture capture = Capture(_ => false);

        Action grab = () => capture.CaptureFrame(ProcessId).Dispose();

        grab.Should().Throw<TargetNotRespondingException>().Which.Message.Should()
            .StartWith("target_not_responding:").And.Contain("it cannot be captured");
        _probes.Should().Equal((new IntPtr(Handle), ExpectedTimeoutMs));
        _printed.Should().Be(0);
    }

    [Fact]
    public void A_screenshot_of_a_window_that_does_not_answer_writes_nothing()
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"unanswered-{Guid.NewGuid():N}.png");
        WindowCapture capture = Capture(_ => false);

        Action shoot = () => capture.Capture(ProcessId, path);

        shoot.Should().Throw<TargetNotRespondingException>();
        _printed.Should().Be(0);
        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public void A_window_that_answers_is_printed()
    {
        using CapturedFrame frame = Capture(_ => true).CaptureFrame(ProcessId);

        frame.Bitmap.Size.Should().Be(new Size(Bounds.Width, Bounds.Height));
        _printed.Should().Be(1);
    }

    [Fact]
    public void A_window_that_is_gone_gets_the_print_error_instead()
    {
        int reads = 0;
        // The window exists when it is measured and is gone when the probe fails.
        WindowCapture capture = new(
            (_, _) => false,
            (Graphics _, IntPtr _, out int win32Error) =>
            {
                win32Error = 1400;
                return false;
            },
            _ => reads++ == 0 ? Bounds : null,
            (_, _) => new IntPtr(Handle));

        Action grab = () => capture.CaptureFrame(ProcessId).Dispose();

        grab.Should().Throw<InvalidOperationException>()
            .Which.Should().NotBeOfType<TargetNotRespondingException>()
            .And.Subject.As<Exception>().Message.Should().StartWith("PrintWindow returned false");
    }

    [Fact]
    public void A_stability_wait_outlasts_a_window_that_is_busy_at_its_first_capture()
    {
        VisualWaiter waiter = new(Capture(probe => probe > BusyPolls), new VisualDiffer());

        OperationResult result = waiter.WaitForStable(
            ProcessId, null, null, new VisualWaitOptions(PollMs: ShortPollMs, StableComparisons: 1),
            TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.Error);
        _probes.Should().HaveCountGreaterThan(BusyPolls);
    }

    [Fact]
    public void A_change_wait_gives_up_on_a_window_still_busy_when_its_time_is_over()
    {
        // A scripted clock: a slow first try on a real one would use up the whole limit.
        ScriptedClock clock = new();
        VisualWaiter waiter = new(Capture(_ => false), new VisualDiffer(), _ => clock);

        Action wait = () => waiter.WaitForChange(
            ProcessId, null, null, new VisualWaitOptions(TimeoutMs: 100, PollMs: ShortPollMs),
            cancellationToken: TestContext.Current.CancellationToken);

        wait.Should().Throw<TargetNotRespondingException>();
        _probes.Should().HaveCountGreaterThan(1);
    }

    [Fact]
    public void A_change_wait_asks_a_busy_window_again_between_captures()
    {
        using Bitmap reference = new(4, 4);
        ScriptedClock clock = new();
        int grabs = 0;

        OperationResult result = VisualWaiter.RunChange(
            reference,
            () => ++grabs <= BusyPolls ? throw Unanswered() : new Bitmap(4, 4),
            (_, _) => new VisualDiffResult(false, 0, 0, 1, null, string.Empty, "fail"),
            new VisualWaitOptions(TimeoutMs: 1000, PollMs: 100),
            new WindowRegion(0, 0, 4, 4),
            clock,
            TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        clock.ElapsedMs.Should().Be(BusyPolls * 100);
    }

    [Fact]
    public void A_stability_wait_lets_the_failure_out_once_its_time_is_over()
    {
        using Bitmap first = new(4, 4);
        ScriptedClock clock = new();

        Action wait = () => VisualWaiter.RunStable(
            first,
            () => throw Unanswered(),
            (_, _) => new VisualDiffResult(true, 1, 1, 0, null, string.Empty, "pass"),
            new VisualWaitOptions(TimeoutMs: 300, PollMs: 100),
            new WindowRegion(0, 0, 4, 4),
            clock,
            TestContext.Current.CancellationToken);

        wait.Should().Throw<TargetNotRespondingException>();
        clock.ElapsedMs.Should().Be(300);
    }

    [Fact]
    public void A_slow_first_capture_counts_in_a_stability_wait_and_the_timeout_says_so()
    {
        long now = 0;
        VisualWaiter waiter = SlowFirstPrint(() => now, ms => now += ms, SlowPrintMs);

        OperationResult result = waiter.WaitForStable(
            ProcessId, null, null, new VisualWaitOptions(TimeoutMs: 2000, PollMs: 100, StableComparisons: 3),
            TestContext.Current.CancellationToken);

        result.Error.Should().StartWith("timed_out:").And.Contain(LateNote(SlowPrintMs));
    }

    [Fact]
    public void A_slow_first_capture_counts_in_a_change_wait_and_the_timeout_says_so()
    {
        long now = 0;
        VisualWaiter waiter = SlowFirstPrint(() => now, ms => now += ms, SlowPrintMs);

        OperationResult result = waiter.WaitForChange(
            ProcessId, null, null, new VisualWaitOptions(TimeoutMs: 2000, PollMs: 100),
            cancellationToken: TestContext.Current.CancellationToken);

        result.Error.Should().StartWith("timed_out:").And.Contain(LateNote(SlowPrintMs));
    }

    [Fact]
    public void A_change_wait_from_a_given_reference_says_that_its_first_picture_came_late()
    {
        long now = 0;
        VisualWaiter waiter = SlowFirstPrint(() => now, ms => now += ms, SlowPrintMs);
        using Bitmap reference = new(Bounds.Width, Bounds.Height);
        using (Graphics graphics = Graphics.FromImage(reference))
        {
            graphics.Clear(Color.Black);
        }

        OperationResult result = waiter.WaitForChange(
            ProcessId, null, null, new VisualWaitOptions(TimeoutMs: 1500, PollMs: 100, SsimThreshold: 0,
                LocalSsimThreshold: 0), reference, TestContext.Current.CancellationToken);

        result.Error.Should().StartWith("timed_out:").And.Contain(LateNote(SlowPrintMs));
    }

    [Fact]
    public void A_timeout_after_a_quick_first_capture_blames_no_late_window()
    {
        long now = 0;
        VisualWaiter waiter = SlowFirstPrint(() => now, ms => now += ms, 1000);

        OperationResult result = waiter.WaitForChange(
            ProcessId, null, null, new VisualWaitOptions(TimeoutMs: 1000, PollMs: 100),
            cancellationToken: TestContext.Current.CancellationToken);

        result.Error.Should().StartWith("timed_out:").And.NotContain("answered only after");
    }

    [Fact]
    public void Print_window_is_called_in_exactly_one_place()
    {
        string source = Path.Combine(RepositoryRoot(), "src");

        string[] calls = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => PrintWindowCall().Matches(File.ReadAllText(file))
                .Select(_ => Path.GetFileName(file)))
            .ToArray();

        // Finding it several folders down also proves that the scan is recursive.
        calls.Should().Equal(CaptureFile);
    }

    // A call through any declaring type; the declaration itself has no dot before the name.
    [GeneratedRegex(@"\.PrintWindow\s*\(")]
    private static partial Regex PrintWindowCall();

    private WindowCapture Capture(Func<int, bool> answers) => new(
        (window, timeoutMs) =>
        {
            _probes.Add((window, timeoutMs));
            return answers(_probes.Count);
        },
        (Graphics _, IntPtr _, out int win32Error) =>
        {
            _printed++;
            win32Error = 0;
            return true;
        },
        _ => Bounds,
        (_, _) => new IntPtr(Handle));

    private static string LateNote(int milliseconds) =>
        $"The window answered only after {milliseconds} ms; the call can be repeated.";

    // Every print shows the same picture; only the first one takes time.
    private static VisualWaiter SlowFirstPrint(Func<long> now, Action<int> advance, int firstPrintMs)
    {
        int prints = 0;
        WindowCapture capture = new(
            (_, _) => true,
            (Graphics _, IntPtr _, out int win32Error) =>
            {
                advance(prints++ == 0 ? firstPrintMs : 0);
                win32Error = 0;
                return true;
            },
            _ => Bounds,
            (_, _) => new IntPtr(Handle));
        return new VisualWaiter(capture, new VisualDiffer(), _ => new SharedTimeClock(now, advance));
    }

    private static TargetNotRespondingException Unanswered() => new(Handle, ProcessId, "it cannot be captured");

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFile)))
            {
                return directory.FullName;
            }
        }
        throw new DirectoryNotFoundException($"{SolutionFile} was not found above {AppContext.BaseDirectory}.");
    }

    /// <summary>A clock started now over a time that the test moves.</summary>
    private sealed class SharedTimeClock(Func<long> now, Action<int> sleep) : IWaitClock
    {
        private readonly long _start = now();

        public long ElapsedMs => now() - _start;

        public void Sleep(int milliseconds) => sleep(milliseconds);
    }

    private sealed class ScriptedClock : IWaitClock
    {
        public long ElapsedMs { get; private set; }

        public void Sleep(int milliseconds) => ElapsedMs += milliseconds;
    }
}
