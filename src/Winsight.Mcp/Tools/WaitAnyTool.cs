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

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.VisualRegression;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

public sealed record WaitAnyBranch(
    string Kind,
    string? Label = null,
    ElementLocator? Locator = null,
    string? WindowTitle = null,
    string? ExpectedText = null);

[McpServerToolType]
public static class WaitAnyTool
{
    private const int DefaultTimeoutMs = 5000;
    private const int MaxTimeoutMs = 60000;
    private const int DefaultPollIntervalMs = 150;
    private const int MaxBranches = 10;

    [McpServerTool(Name = "wait_any", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Wait until the FIRST of 1..10 competing conditions holds (e.g. success text OR error dialog OR window opened OR visual change). " +
                 "Supported branch kinds: element_exists, element_not_exists, value_contains, window_open, window_closed, ocr_contains, visual_change. " +
                 "Returns { matched: true, matchedIndex, label, kind, elapsedMs, evidence } as soon as any branch matches, or fails with timed_out. Read-only.")]
    public static Task<string> WaitAny(
        SceneStore store,
        SessionTarget target,
        [Description("1..10 candidate conditions to race in parallel on each poll tick.")]
        WaitAnyBranch[] conditions,
        [Description("Maximum wait in milliseconds (100..60000, default 5000).")]
        int timeoutMs = DefaultTimeoutMs,
        [Description("Polling interval in milliseconds (50..2000, default 150).")]
        int pollIntervalMs = DefaultPollIntervalMs,
        [Description("Target process id. Optional; falls back to set_target.")]
        int? processId = null,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
        => WaitForAny(
            store, target, conditions, store.Services.ElementState.Probe, timeoutMs, pollIntervalMs,
            processId, progress, cancellationToken);

    /// <summary>The wait itself, with the element lookup replaceable by tests.</summary>
    internal static Task<string> WaitForAny(
        SceneStore store,
        SessionTarget target,
        WaitAnyBranch[] conditions,
        Func<int, ElementLocator, string?, ElementProbe> probeElement,
        int timeoutMs = DefaultTimeoutMs,
        int pollIntervalMs = DefaultPollIntervalMs,
        int? processId = null,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
        => ToolSafety.SafeInvokeAsync(async () =>
        {
            if (!target.TryResolve(processId, out int pid, out string targetError))
            {
                return Serialize(AgentFailure.TargetRefused(targetError, () => AgentFailure.Repairable("missing_target", targetError, "target_resolution", "set_target")));
            }
            if (conditions is null || conditions.Length is < 1 or > MaxBranches)
            {
                return Serialize(OperationResult.Failure($"conditions must contain 1..{MaxBranches} items."));
            }
            if (timeoutMs is < 100 or > MaxTimeoutMs)
            {
                return Serialize(OperationResult.Failure($"timeoutMs must be 100..{MaxTimeoutMs}."));
            }
            if (pollIntervalMs is < 50 or > 2000)
            {
                return Serialize(OperationResult.Failure("pollIntervalMs must be 50..2000."));
            }

            for (int i = 0; i < conditions.Length; i++)
            {
                string? error = ValidateBranch(conditions[i]);
                if (error is not null)
                {
                    return Serialize(OperationResult.Failure($"conditions[{i}]: {error}"));
                }
            }

            int requestedMs = timeoutMs;
            int? capMs = CallCapPolicy.CapFor(requestedMs);
            timeoutMs = capMs ?? requestedMs;
            Dictionary<int, CapturedFrame> visualBaselines = new();
            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                long lastProgressMs = 0;
                // What a window that did not answer said, kept for the timeout.
                string? silence = null;
                // The window filters that met a silence, in the first pictures or in a pass.
                // A window that gives no first picture now is asked again by the passes.
                HashSet<string> unanswered = new(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < conditions.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Another silent window could cost as much again, past the time the wait was given.
                    if (silence is not null && stopwatch.ElapsedMilliseconds >= timeoutMs)
                    {
                        break;
                    }
                    if (conditions[i].Kind == "visual_change")
                    {
                        TakeFirstPicture(
                            store.Services, pid, conditions[i], i, visualBaselines, unanswered, ref silence);
                    }
                }

                // element_not_exists branches whose walk has not completed once.
                HashSet<int> unwalked = new(Enumerable.Range(0, conditions.Length)
                    .Where(i => conditions[i].Kind == "element_not_exists"));
                HashSet<int> unevaluated = new(Enumerable.Range(0, conditions.Length));
                bool firstPass = true;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // The window filters whose window did not answer during this pass.
                    HashSet<string> silent = new(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < conditions.Length; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        // A silent window can cost a lot per branch: past the limit, only the list of
                        // windows is still read, which asks nothing of it. The first pass also evaluates a
                        // branch whose window was never silent, unless it has no picture to compare with.
                        string filter = conditions[i].WindowTitle ?? string.Empty;
                        if (silence is not null && stopwatch.ElapsedMilliseconds >= timeoutMs &&
                            conditions[i].Kind is not ("window_open" or "window_closed") &&
                            (!firstPass || unanswered.Contains(filter) ||
                             (conditions[i].Kind == "visual_change" && !visualBaselines.ContainsKey(i))))
                        {
                            continue;
                        }
                        unevaluated.Remove(i);
                        string? heard = null;
                        (bool matched, object? evidence, bool complete) = EvaluateBranch(
                            store.Services, pid, conditions[i], i, visualBaselines, probeElement,
                            silent, ref heard);
                        if (heard is not null)
                        {
                            silence = heard;
                            unanswered.Add(filter);
                        }
                        if (complete)
                        {
                            unwalked.Remove(i);
                        }
                        if (matched)
                        {
                            progress?.Report(new ProgressNotificationValue
                            {
                                Progress = timeoutMs,
                                Total = timeoutMs,
                                Message = $"Matched branch {i} ({conditions[i].Label ?? conditions[i].Kind}).",
                            });
                            return Serialize(OperationResult.OkWith(new
                            {
                                matched = true,
                                matchedIndex = i,
                                label = conditions[i].Label,
                                kind = conditions[i].Kind,
                                elapsedMs = stopwatch.ElapsedMilliseconds,
                                evidence,
                            }));
                        }
                    }

                    firstPass = false;
                    if (progress is not null && stopwatch.ElapsedMilliseconds - lastProgressMs >= 1000)
                    {
                        lastProgressMs = stopwatch.ElapsedMilliseconds;
                        progress.Report(new ProgressNotificationValue
                        {
                            Progress = Math.Min(timeoutMs, (float)stopwatch.ElapsedMilliseconds),
                            Total = timeoutMs,
                            Message = $"Waiting for any of {conditions.Length} conditions ({stopwatch.ElapsedMilliseconds}/{timeoutMs} ms)...",
                        });
                    }

                    await Task.Delay(Math.Min(pollIntervalMs, Math.Max(1, timeoutMs - (int)stopwatch.ElapsedMilliseconds)), cancellationToken)
                        .ConfigureAwait(false);
                } while (stopwatch.ElapsedMilliseconds < timeoutMs);

                string silenceNote =
                    silence is null ? string.Empty : $" A window did not answer during the wait: {silence}";
                if (capMs is int cap)
                {
                    return Serialize(CallCapPolicy.Capped(
                        cap, requestedMs, stopwatch.ElapsedMilliseconds,
                        new { matched = false, branchCount = conditions.Length },
                        advice: silence is null ? null : "Call again to keep waiting." + silenceNote));
                }
                return Serialize(OperationResult.FailureWith(
                    $"timed_out: none of the {conditions.Length} conditions held within {timeoutMs} ms." +
                    (unwalked.Count == 0
                        ? string.Empty
                        : $" The UI Automation walk never completed for branch(es) {string.Join(", ", unwalked)}, " +
                          "so absence could not be established.") +
                    (unevaluated.Count == 0
                        ? string.Empty
                        : $" Branch(es) {string.Join(", ", unevaluated.Order())} were never evaluated.") +
                    silenceNote,
                    new { matched = false, elapsedMs = stopwatch.ElapsedMilliseconds, branchCount = conditions.Length }));
            }
            finally
            {
                foreach (CapturedFrame frame in visualBaselines.Values)
                {
                    frame.Dispose();
                }
            }
        }, cancellationToken: cancellationToken);

    internal static string? ValidateBranch(WaitAnyBranch branch)
    {
        if (branch is null || string.IsNullOrWhiteSpace(branch.Kind)) return "kind is required.";
        return branch.Kind switch
        {
            "element_exists" or "element_not_exists" => branch.Locator is null || branch.Locator.IsEmpty
                ? "a non-empty locator is required."
                : null,
            "value_contains" => branch.Locator is null || branch.Locator.IsEmpty || string.IsNullOrEmpty(branch.ExpectedText)
                ? "a non-empty locator and expectedText are required."
                : null,
            "window_open" or "window_closed" => string.IsNullOrWhiteSpace(branch.WindowTitle) ? "windowTitle is required." : null,
            "ocr_contains" => string.IsNullOrWhiteSpace(branch.ExpectedText) ? "expectedText is required." : null,
            "visual_change" => null,
            _ => $"Unknown branch kind '{branch.Kind}'. Accepted: element_exists, element_not_exists, value_contains, window_open, window_closed, ocr_contains, visual_change.",
        };
    }

    // The picture a visual_change branch compares with, unless its window does not answer.
    private static void TakeFirstPicture(
        SceneServices services,
        int pid,
        WaitAnyBranch branch,
        int index,
        Dictionary<int, CapturedFrame> visualBaselines,
        HashSet<string> silent,
        ref string? silence)
    {
        string filter = branch.WindowTitle ?? string.Empty;
        if (silent.Contains(filter))
        {
            return;
        }
        try
        {
            visualBaselines[index] = services.Capture.CaptureFrame(pid, branch.WindowTitle);
        }
        catch (TargetNotRespondingException ex)
        {
            silent.Add(filter);
            silence = ex.Message;
        }
    }

    private static (bool Matched, object? Evidence, bool Complete) EvaluateBranch(
        SceneServices services,
        int pid,
        WaitAnyBranch branch,
        int index,
        Dictionary<int, CapturedFrame> visualBaselines,
        Func<int, ElementLocator, string?, ElementProbe> probeElement,
        HashSet<string> silent,
        ref string? silence)
    {
        // A window that did not answer is not asked again before the next pass.
        string filter = branch.WindowTitle ?? string.Empty;
        if (branch.Kind is "ocr_contains" or "visual_change" && silent.Contains(filter))
        {
            return (false, null, true);
        }
        switch (branch.Kind)
        {
            case "element_exists":
                {
                    OperationResult read = probeElement(pid, branch.Locator!, branch.WindowTitle).Result;
                    silence = SilenceIn(read) ?? silence;
                    return (read.Success, read.Data, true);
                }
            case "element_not_exists":
                {
                    ElementProbe probe = probeElement(pid, branch.Locator!, branch.WindowTitle);
                    silence = SilenceIn(probe.Result) ?? silence;
                    return (probe.ProvesAbsence, probe.Result.Error, probe.Complete);
                }
            case "value_contains":
                {
                    OperationResult read = probeElement(pid, branch.Locator!, branch.WindowTitle).Result;
                    silence = SilenceIn(read) ?? silence;
                    if (!read.Success || read.Data is not ElementState state) return (false, null, true);
                    bool hit = (state.Value?.Contains(branch.ExpectedText!, StringComparison.OrdinalIgnoreCase) ?? false) ||
                               state.Name.Contains(branch.ExpectedText!, StringComparison.OrdinalIgnoreCase);
                    return (hit, state, true);
                }
            case "window_open":
                {
                    IReadOnlyList<WindowDescriptor> windows = services.Windows.List(pid);
                    WindowDescriptor? found = windows.FirstOrDefault(w => w.Title.Contains(branch.WindowTitle!, StringComparison.OrdinalIgnoreCase));
                    return (found is not null, found, true);
                }
            case "window_closed":
                {
                    IReadOnlyList<WindowDescriptor> windows = services.Windows.List(pid);
                    bool stillOpen = windows.Any(w => w.Title.Contains(branch.WindowTitle!, StringComparison.OrdinalIgnoreCase));
                    return (!stillOpen, windows, true);
                }
            case "ocr_contains":
                {
                    OperationResult ocr;
                    try
                    {
                        ocr = services.Ocr.Read(pid, branch.WindowTitle);
                    }
                    catch (TargetNotRespondingException ex)
                    {
                        // No picture of this window on this poll; another branch can still win.
                        silent.Add(filter);
                        silence = ex.Message;
                        return (false, null, true);
                    }
                    if (!ocr.Success || ocr.Data is not VisualTextResult text) return (false, null, true);
                    return (text.Text.Contains(branch.ExpectedText!, StringComparison.OrdinalIgnoreCase), text, true);
                }
            case "visual_change":
                {
                    if (!visualBaselines.TryGetValue(index, out CapturedFrame? visualBaseline))
                    {
                        // The first picture is what later passes compare with: nothing to match yet.
                        TakeFirstPicture(services, pid, branch, index, visualBaselines, silent, ref silence);
                        return (false, null, true);
                    }
                    try
                    {
                        using CapturedFrame current = services.Capture.CaptureFrame(pid, branch.WindowTitle);
                        VisualDiffResult diff = services.VisualDiffer.Compare(visualBaseline.Bitmap, current.Bitmap, VisualDiffOptions.FromEnvironment());
                        return (!diff.Passed, new { diff.Ssim, diff.LocalSsimMin, diff.PixelDiffRatio }, true);
                    }
                    catch (TargetNotRespondingException ex)
                    {
                        silent.Add(filter);
                        silence = ex.Message;
                        return (false, null, true);
                    }
                }
            default:
                return (false, null, true);
        }
    }

    // The message of an element read that failed because its window did not answer.
    private static string? SilenceIn(OperationResult read) =>
        read.Error is { } error && error.StartsWith(TargetNotRespondingException.Code, StringComparison.Ordinal)
            ? error
            : null;

    private static string Serialize(object value) => JsonSerializer.Serialize(value, JsonOptions.Default);
}
