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
using System.Globalization;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Core.Modules.VisualRegression;

/// <summary>
/// Bounds of a visual wait. <see cref="StableComparisons"/> is the number of
/// consecutive frame-to-frame comparisons that must show no change for the
/// window to count as settled. Null thresholds fall back to the
/// <c>WINSIGHT_VISUAL_*</c> settings of <c>compare_visual_baseline</c>.
/// </summary>
public sealed record VisualWaitOptions(
    int TimeoutMs = VisualWaitOptions.DefaultTimeoutMs,
    int PollMs = VisualWaitOptions.DefaultPollMs,
    int StableComparisons = VisualWaitOptions.DefaultStableComparisons,
    double? SsimThreshold = null,
    double? LocalSsimThreshold = null)
{
    public const int DefaultTimeoutMs = 5000;
    public const int MaxTimeoutMs = 60_000;
    public const int DefaultPollMs = 100;
    public const int MinPollMs = 20;
    public const int MaxPollMs = 5000;
    public const int DefaultStableComparisons = 3;
    public const int MaxStableComparisons = 50;

    public string? Validate() =>
        TimeoutMs is < 0 or > MaxTimeoutMs
            ? Bound(nameof(TimeoutMs), 0, MaxTimeoutMs, TimeoutMs)
            : PollMs is < MinPollMs or > MaxPollMs
                ? Bound(nameof(PollMs), MinPollMs, MaxPollMs, PollMs)
                : StableComparisons is < 1 or > MaxStableComparisons
                    ? Bound(nameof(StableComparisons), 1, MaxStableComparisons, StableComparisons)
                    : SsimThreshold is < 0 or > 1 || LocalSsimThreshold is < 0 or > 1
                        ? "Thresholds must be between 0 and 1."
                        : null;

    private static string Bound(string name, int min, int max, int value) =>
        string.Create(CultureInfo.InvariantCulture, $"{name} must be between {min} and {max} (got {value}).");
}

/// <summary>Outcome of a visual wait; the scores are those of the last comparison.</summary>
public sealed record VisualWaitResult(
    string Condition,
    bool Met,
    long ElapsedMs,
    int Frames,
    double Ssim,
    double LocalSsimMin,
    double PixelDiffRatio,
    WindowRegion Region,
    WindowRegion? ChangingRegion = null,
    WindowRegion? ChangedRegion = null);

/// <summary>Elapsed time and sleeping, replaced by a scripted clock in tests.</summary>
internal interface IWaitClock
{
    long ElapsedMs { get; }

    void Sleep(int milliseconds);
}

internal sealed class StopwatchClock(CancellationToken cancellationToken = default) : IWaitClock
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    public long ElapsedMs => _stopwatch.ElapsedMilliseconds;

    // Returns early when the caller gives up; the loops check the token next.
    public void Sleep(int milliseconds) => _ = cancellationToken.WaitHandle.WaitOne(milliseconds);
}

/// <summary>
/// Waits on what a window shows instead of sleeping: until it differs from a
/// reference image, or until successive captures stop changing. Change is
/// judged by the same criteria as <c>compare_visual_baseline</c> (global SSIM,
/// worst-block local SSIM, pixel ratio), so a small status text change
/// counts. Captures stay in memory.
/// </summary>
public sealed class VisualWaiter
{
    public const string ConditionChange = "change";
    public const string ConditionStable = "stable";
    private const string TimedOutCode = "timed_out";
    // A first picture later than this is why a wait may have run out of time.
    private const int LateFirstPictureMs = 1000;

    private readonly WindowCapture _capture;
    private readonly VisualDiffer _differ;
    private readonly Func<CancellationToken, IWaitClock> _startClock;

    public VisualWaiter(WindowCapture capture, VisualDiffer differ)
        : this(capture, differ, token => new StopwatchClock(token))
    {
    }

    internal VisualWaiter(
        WindowCapture capture, VisualDiffer differ, Func<CancellationToken, IWaitClock> startClock)
    {
        _capture = capture;
        _differ = differ;
        _startClock = startClock;
    }

    /// <summary>
    /// Wait until the window (or region) differs from <paramref name="reference"/>,
    /// or from a capture taken now when no reference is given.
    /// </summary>
    public OperationResult WaitForChange(
        int processId,
        string? windowTitle,
        WindowRegion? region,
        VisualWaitOptions options,
        Bitmap? reference = null,
        CancellationToken cancellationToken = default)
    {
        if (options.Validate() is { } invalid)
        {
            return OperationResult.Failure(invalid);
        }
        VisualDiffOptions diff = DiffOptions(options);
        // Started before the first capture: the time limit bounds the whole call.
        IWaitClock clock = _startClock(cancellationToken);
        using CapturedFrame? initial = reference is null
            ? Grab(() => _capture.CaptureFrame(processId, windowTitle, region), options, clock, cancellationToken)
            : null;
        long? firstPictureMs = initial is null ? null : clock.ElapsedMs;
        WindowRegion used = initial?.Region ?? region ?? new WindowRegion(0, 0, reference!.Width, reference.Height);
        return RunChange(
            reference ?? initial!.Bitmap,
            () => _capture.CaptureFrame(processId, windowTitle, region).Detach(),
            (a, b) => _differ.Compare(a, b, diff),
            options,
            used,
            clock,
            firstPictureMs,
            cancellationToken);
    }

    /// <summary>Wait until successive captures of the window (or region) stop changing.</summary>
    public OperationResult WaitForStable(
        int processId,
        string? windowTitle,
        WindowRegion? region,
        VisualWaitOptions options,
        CancellationToken cancellationToken = default)
    {
        if (options.Validate() is { } invalid)
        {
            return OperationResult.Failure(invalid);
        }
        VisualDiffOptions diff = DiffOptions(options);
        IWaitClock clock = _startClock(cancellationToken);
        using CapturedFrame first = Grab(
            () => _capture.CaptureFrame(processId, windowTitle, region), options, clock, cancellationToken);
        return RunStable(
            first.Bitmap,
            () => _capture.CaptureFrame(processId, windowTitle, region).Detach(),
            (a, b) => _differ.Compare(a, b, diff),
            options,
            first.Region,
            clock,
            cancellationToken);
    }

    internal static OperationResult RunChange(
        Bitmap reference,
        Func<Bitmap> grab,
        Func<Bitmap, Bitmap, VisualDiffResult> compare,
        VisualWaitOptions options,
        WindowRegion region,
        IWaitClock clock,
        CancellationToken cancellationToken = default) =>
        RunChange(reference, grab, compare, options, region, clock, firstPictureMs: null, cancellationToken);

    // firstPictureMs is when a reference taken on this clock arrived, or null when it came from elsewhere.
    private static OperationResult RunChange(
        Bitmap reference,
        Func<Bitmap> grab,
        Func<Bitmap, Bitmap, VisualDiffResult> compare,
        VisualWaitOptions options,
        WindowRegion region,
        IWaitClock clock,
        long? firstPictureMs,
        CancellationToken cancellationToken)
    {
        int frames = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VisualDiffResult last;
            WindowRegion? changed = null;
            using (Bitmap current = Grab(grab, options, clock, cancellationToken))
            {
                // With a reference from elsewhere, the first grab is the first picture of the window.
                firstPictureMs ??= clock.ElapsedMs;
                frames++;
                last = compare(reference, current);
                if (!last.Passed)
                {
                    changed = ChangedBlocks.BoundingBox(reference, current, region);
                }
            }
            if (!last.Passed)
            {
                return OperationResult.OkWith(
                    Result(ConditionChange, true, clock, frames, last, region) with { ChangedRegion = changed });
            }
            if (clock.ElapsedMs >= options.TimeoutMs)
            {
                return OperationResult.FailureWith(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{TimedOutCode}: no visible change within {options.TimeoutMs} ms ({frames} captures; " +
                        $"last SSIM {last.Ssim:F4}, local SSIM {last.LocalSsimMin:F4}).") +
                    LateAnswerNote(firstPictureMs.Value),
                    Result(ConditionChange, false, clock, frames, last, region));
            }
            clock.Sleep(options.PollMs);
        }
    }

    internal static OperationResult RunStable(
        Bitmap first,
        Func<Bitmap> grab,
        Func<Bitmap, Bitmap, VisualDiffResult> compare,
        VisualWaitOptions options,
        WindowRegion region,
        IWaitClock clock,
        CancellationToken cancellationToken = default)
    {
        long firstPictureMs = clock.ElapsedMs;
        Bitmap previous = (Bitmap)first.Clone();
        int frames = 1;
        int unchanged = 0;
        try
        {
            while (true)
            {
                clock.Sleep(options.PollMs);
                cancellationToken.ThrowIfCancellationRequested();
                Bitmap current = Grab(grab, options, clock, cancellationToken);
                frames++;
                VisualDiffResult last = compare(previous, current);
                unchanged = last.Passed ? unchanged + 1 : 0;
                bool timedOut = unchanged < options.StableComparisons && clock.ElapsedMs >= options.TimeoutMs;
                // Only a timeout reports it, and the previous frame is gone after this.
                WindowRegion? changing = timedOut ? ChangedBlocks.BoundingBox(previous, current, region) : null;
                previous.Dispose();
                previous = current;
                if (unchanged >= options.StableComparisons)
                {
                    return OperationResult.OkWith(Result(ConditionStable, true, clock, frames, last, region));
                }
                if (timedOut)
                {
                    return OperationResult.FailureWith(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"{TimedOutCode}: the window was still changing after {options.TimeoutMs} ms " +
                            $"({frames} captures; needed {options.StableComparisons} unchanged comparisons in a row).") +
                        ChangingAdvice(changing, region) + LateAnswerNote(firstPictureMs),
                        Result(ConditionStable, false, clock, frames, last, region) with { ChangingRegion = changing });
                }
            }
        }
        finally
        {
            previous.Dispose();
        }
    }

    // A wait outlasts a busy window: it asks again for as long as the wait has time left.
    internal static T Grab<T>(
        Func<T> capture, VisualWaitOptions options, IWaitClock clock, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return capture();
            }
            catch (TargetNotRespondingException) when (clock.ElapsedMs < options.TimeoutMs)
            {
                clock.Sleep(options.PollMs);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private static string LateAnswerNote(long firstPictureMs) =>
        firstPictureMs <= LateFirstPictureMs
            ? string.Empty
            : string.Create(
                CultureInfo.InvariantCulture,
                $" The window answered only after {firstPictureMs} ms; the call can be repeated.");

    // Nothing can be left out when the whole waited area moves.
    private static string ChangingAdvice(WindowRegion? changing, WindowRegion waited) =>
        changing is null || (changing.Width >= waited.Width && changing.Height >= waited.Height)
            ? string.Empty
            : string.Create(
                CultureInfo.InvariantCulture,
                $" Still changing in ({changing.X}, {changing.Y}, {changing.Width}x{changing.Height}): " +
                $"pass a region that excludes it.");

    private static VisualDiffOptions DiffOptions(VisualWaitOptions options) =>
        VisualDiffOptions.FromEnvironment(
            ssimThreshold: options.SsimThreshold,
            localSsimThreshold: options.LocalSsimThreshold);

    private static VisualWaitResult Result(
        string condition, bool met, IWaitClock clock, int frames, VisualDiffResult last, WindowRegion region) =>
        new(condition, met, clock.ElapsedMs, frames, last.Ssim, last.LocalSsimMin, last.PixelDiffRatio, region);
}
