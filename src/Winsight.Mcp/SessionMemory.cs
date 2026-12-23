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
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Winsight.Core.Models;
using Winsight.Mcp.Tools;

namespace Winsight.Mcp;

public sealed record LocatorMemoryEntry(
    string Key,
    string AffordanceId,
    int ProcessId,
    string? WindowTitle,
    string ControlType,
    string? AutomationId,
    string Name,
    string RecommendedLocator,
    DateTime LastSeenUtc,
    int SeenCount);

public sealed record SessionFailure(
    DateTime TimestampUtc,
    string ToolName,
    string Code,
    string Message,
    string? SuggestedTool);

public sealed record LoopWarning(
    string ToolName,
    string Code,
    int ConsecutiveFailures,
    string PivotSuggestion);

/// <summary>How the last batch ended, as reported by <see cref="LastBatch.Outcome"/>.</summary>
public static class BatchOutcome
{
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string TimedOut = "timed_out";
    public const string ForegroundChanged = "foreground_changed";
    public const string Cancelled = "cancelled";
}

/// <summary>
/// One step that ran. It deliberately has no error message, data or typed text:
/// those quote field values and text read on the screen.
/// </summary>
public sealed record LastBatchStep(int Index, string Action, string? Label, bool Success, string? Code);

/// <summary>What a finished (or abandoned) batch reports to the session memory.</summary>
public sealed record BatchOutcomeReport(
    string Outcome,
    int Completed,
    int? FailedAtIndex,
    int? InterruptedAtIndex,
    string? TracePath,
    IReadOnlyList<LastBatchStep> Steps);

public sealed record LastBatch(
    string ToolName,
    string Outcome,
    DateTime StartedAtUtc,
    DateTime? FinishedAtUtc,
    int? ProcessId,
    int Completed,
    int Total,
    int? FailedAtIndex,
    int? InterruptedAtIndex,
    string? TracePath,
    IReadOnlyList<LastBatchStep> Steps,
    int OmittedSteps,
    int? CurrentIndex = null);

public sealed record SessionMemorySnapshot(
    int? TargetProcessId,
    string? LastWindowTitle,
    DateTime? LastObservationUtc,
    IReadOnlyList<LocatorMemoryEntry> Locators,
    IReadOnlyList<SessionFailure> Failures,
    LastBatch? LastBatch = null);

public sealed record LocatorMemoryMatch(
    int Score,
    string Reason,
    LocatorMemoryEntry Entry);

public sealed class SessionMemory
{
    internal const int MaxBatchSteps = 50;
    internal const int MaxBatchTextLength = 80;
    private const int MaxEntries = 200;
    private const int MaxFailures = 50;
    private const int MaxVerifiedSteps = 20;
    private const int MaxTypedTexts = 200;
    internal const int MaxProcesses = 16;
    private static readonly char[] TermSeparators = { ' ', '-', '_', '.', ':' };

    private readonly object _gate = new();
    private readonly Dictionary<string, LocatorMemoryEntry> _locators = new(StringComparer.Ordinal);
    private readonly List<SessionFailure> _failures = new();
    private readonly Dictionary<int, ProcessHistory> _histories = new();
    private long _historyUse;
    private string? _lastWindowTitle;
    private DateTime? _lastObservationUtc;
    private LastBatch? _lastBatch;
    private long _batchSequence;
    private long _lastBatchId;

    /// <summary>When a process started, null when that cannot be read; replaceable in tests.</summary>
    internal Func<int, long?> ReadProcessStart { get; init; } = ReadStart;

    /// <summary>What one process was asked to do. Never part of a snapshot or a file.</summary>
    private sealed class ProcessHistory
    {
        public long? Started { get; set; }
        public long LastUse { get; set; }
        public List<ProfileStep> Steps { get; } = new();
        public List<string> TypedTexts { get; } = new();
        public List<SkippedStep> Skipped { get; } = new();
        public int Ordinal { get; set; }
    }

    /// <summary>Record that a batch is running and return the id that ends it.</summary>
    public long BeginBatch(string toolName, int? processId, int total)
    {
        lock (_gate)
        {
            _lastBatchId = ++_batchSequence;
            _lastBatch = new LastBatch(
                toolName, BatchOutcome.Running, DateTime.UtcNow, null, processId, 0, total, null, null, null, [], 0);
            return _lastBatchId;
        }
    }

    /// <summary>
    /// Publish what a running batch has done so far, so that it can be read even
    /// if the batch never returns. <paramref name="currentIndex"/> is the step
    /// whose input may already have been sent.
    /// </summary>
    public void ReportProgress(long id, int completed, IReadOnlyList<LastBatchStep> steps, int? currentIndex) =>
        Publish(id, new BatchOutcomeReport(BatchOutcome.Running, completed, null, null, null, steps), currentIndex);

    /// <summary>
    /// Publish how a batch ended, unless a batch that started later already holds
    /// the entry. May be called again for the same batch, to add its trace path.
    /// </summary>
    public void EndBatch(long id, BatchOutcomeReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        Publish(id, report, currentIndex: null);
    }

    private void Publish(long id, BatchOutcomeReport report, int? currentIndex)
    {
        LastBatchStep[] kept = report.Steps
            .TakeLast(MaxBatchSteps)
            .Select(step => step with { Action = Cut(step.Action)!, Label = Cut(step.Label) })
            .ToArray();

        lock (_gate)
        {
            // Only the batch that started last may write the entry; Clear() drops it for good.
            if (id != _lastBatchId || _lastBatch is null)
            {
                return;
            }

            _lastBatch = _lastBatch with
            {
                Outcome = report.Outcome,
                FinishedAtUtc = report.Outcome == BatchOutcome.Running ? null : DateTime.UtcNow,
                Completed = report.Completed,
                FailedAtIndex = report.FailedAtIndex,
                InterruptedAtIndex = report.InterruptedAtIndex,
                TracePath = report.TracePath,
                Steps = kept,
                OmittedSteps = report.Steps.Count - kept.Length,
                CurrentIndex = currentIndex,
            };
        }
    }

    private static string? Cut(string? text)
    {
        if (text is null || text.Length <= MaxBatchTextLength)
        {
            return text;
        }

        // Half a surrogate pair does not serialize.
        int length = char.IsHighSurrogate(text[MaxBatchTextLength - 1])
            ? MaxBatchTextLength - 1
            : MaxBatchTextLength;
        return text[..length];
    }

    public void RecordObservation(
        int processId,
        string? windowTitle,
        IReadOnlyList<UiInteractable> elements)
    {
        ArgumentNullException.ThrowIfNull(elements);

        lock (_gate)
        {
            DateTime now = DateTime.UtcNow;
            _lastWindowTitle = windowTitle;
            _lastObservationUtc = now;

            foreach (UiInteractable element in elements)
            {
                if (string.IsNullOrWhiteSpace(element.RecommendedLocator))
                {
                    continue;
                }

                string key = BuildKey(processId, windowTitle, element);
                int seenCount = _locators.TryGetValue(key, out LocatorMemoryEntry? existing)
                    ? existing.SeenCount + 1
                    : 1;
                _locators[key] = new LocatorMemoryEntry(
                    key,
                    element.AffordanceId,
                    processId,
                    windowTitle,
                    element.ControlType,
                    element.AutomationId,
                    element.Name,
                    element.RecommendedLocator,
                    now,
                    seenCount);
            }

            PruneLocators();
        }
    }

    public LoopWarning? RecordFailure(string toolName, string code, string message, string? suggestedTool)
    {
        lock (_gate)
        {
            _failures.Add(new SessionFailure(DateTime.UtcNow, toolName, code, message, suggestedTool));
            if (_failures.Count > MaxFailures)
            {
                _failures.RemoveRange(0, _failures.Count - MaxFailures);
            }

            int streak = 0;
            for (int i = _failures.Count - 1; i >= 0; i--)
            {
                SessionFailure item = _failures[i];
                if (string.Equals(item.ToolName, toolName, StringComparison.Ordinal) &&
                    string.Equals(item.Code, code, StringComparison.Ordinal))
                {
                    streak++;
                }
                else
                {
                    break;
                }
            }

            return streak >= 2
                ? new LoopWarning(toolName, code, streak, SuggestPivot(code))
                : null;
        }
    }

    private static string SuggestPivot(string code) => code switch
    {
        ToolAccessPolicy.PolicyDeniedCode or ToolAccessPolicy.OwnHostProtectedCode or UserActivityPolicy.StoppedByUserCode
            => "The owner set this limit: stop and tell the user, do not try another tool.",
        ActionInvoker.BackgroundUnsupportedCode
            => "Nothing can do this action in the background: do not retry with backgroundOnly=true.",
        "stale" => "Target changed repeatedly; call capture_scene to inspect visual layout or broaden the postcondition (any_change / visual_change).",
        "dispatched_unconfirmed" => "Action dispatched without confirming expected state twice; call observe_scene or capture_scene to inspect actual UI state before acting again.",
        "user_active" => "Human input interrupted repeatedly; call wait_for_user_idle before retrying.",
        "locator_not_found" or "locator_ambiguous" => "Locator failed repeatedly; call repair_locator or observe_scene(includeOcr=true) + capture_scene.",
        "blocked" => "Action was blocked repeatedly; inspect the returned message and call get_agent_state or observe_scene.",
        _ => "Repeated failure detected; change strategy (capture_scene, click_point, key_chord, or observe_dom_scene) instead of repeating the same call.",
    };

    public IReadOnlyList<LocatorMemoryMatch> Find(
        string query,
        int? processId = null,
        string? windowTitle = null,
        int maxResults = 10)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<LocatorMemoryMatch>();
        }

        string[] terms = SplitTerms(query);
        lock (_gate)
        {
            return _locators.Values
                .Where(entry => processId is null || entry.ProcessId == processId)
                .Where(entry => string.IsNullOrEmpty(windowTitle) ||
                    string.Equals(entry.WindowTitle, windowTitle, StringComparison.OrdinalIgnoreCase) ||
                    (entry.WindowTitle?.Contains(windowTitle, StringComparison.OrdinalIgnoreCase) ?? false))
                .Select(entry => Score(entry, query, terms))
                .Where(match => match.Score > 0)
                .OrderByDescending(match => match.Score)
                .ThenByDescending(match => match.Entry.LastSeenUtc)
                .Take(Math.Max(1, maxResults))
                .ToList();
        }
    }

    public SessionMemorySnapshot Snapshot(int? targetProcessId)
    {
        lock (_gate)
        {
            return new SessionMemorySnapshot(
                targetProcessId,
                _lastWindowTitle,
                _lastObservationUtc,
                _locators.Values
                    .OrderByDescending(entry => entry.LastSeenUtc)
                    .ThenByDescending(entry => entry.SeenCount)
                    .Take(50)
                    .ToList(),
                _failures
                    .OrderByDescending(failure => failure.TimestampUtc)
                    .ToList(),
                _lastBatch);
        }
    }

    public void RecordVerifiedStep(int processId, ProfileStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        long? started = ReadProcessStart(processId);
        lock (_gate)
        {
            Append(OpenHistory(processId, started).Steps, step, MaxVerifiedSteps);
        }
    }

    public IReadOnlyList<ProfileStep> GetVerifiedSteps(int processId)
    {
        long? started = ReadProcessStart(processId);
        lock (_gate)
        {
            return FindHistory(processId, started)?.Steps.ToArray() ?? [];
        }
    }

    /// <summary>Remember a text sent to a process, to keep it out of the steps saved later.</summary>
    internal void RememberTypedText(int processId, string text)
    {
        if (text.Length == 0) return;
        long? started = ReadProcessStart(processId);
        lock (_gate)
        {
            Append(OpenHistory(processId, started).TypedTexts, text, MaxTypedTexts);
        }
    }

    internal IReadOnlyList<string> GetTypedTexts(int processId)
    {
        long? started = ReadProcessStart(processId);
        lock (_gate)
        {
            return FindHistory(processId, started)?.TypedTexts.ToArray() ?? [];
        }
    }

    /// <summary>The position, counted from 1, of the next verified step, kept or not.</summary>
    internal int NextVerifiedStepOrdinal(int processId)
    {
        long? started = ReadProcessStart(processId);
        lock (_gate)
        {
            return ++OpenHistory(processId, started).Ordinal;
        }
    }

    internal void SkipVerifiedStep(int processId, SkippedStep step)
    {
        long? started = ReadProcessStart(processId);
        lock (_gate)
        {
            Append(OpenHistory(processId, started).Skipped, step, MaxVerifiedSteps);
        }
    }

    internal IReadOnlyList<SkippedStep> GetSkippedSteps(int processId)
    {
        long? started = ReadProcessStart(processId);
        lock (_gate)
        {
            return FindHistory(processId, started)?.Skipped.ToArray() ?? [];
        }
    }

    /// <summary>Drop the history of a process that was closed.</summary>
    internal void Forget(int processId)
    {
        lock (_gate)
        {
            _histories.Remove(processId);
        }
    }

    // A process that reuses the id of an ended one has another start time and no history.
    private ProcessHistory? FindHistory(int processId, long? started)
    {
        if (!_histories.TryGetValue(processId, out ProcessHistory? history)) return null;
        if (started is not null && history.Started is not null && history.Started != started)
        {
            _histories.Remove(processId);
            return null;
        }
        history.Started ??= started;
        history.LastUse = ++_historyUse;
        return history;
    }

    private ProcessHistory OpenHistory(int processId, long? started)
    {
        if (FindHistory(processId, started) is { } known) return known;
        if (_histories.Count >= MaxProcesses)
        {
            _histories.Remove(_histories.MinBy(pair => pair.Value.LastUse).Key);
        }
        ProcessHistory history = new() { Started = started, LastUse = ++_historyUse };
        _histories.Add(processId, history);
        return history;
    }

    private static long? ReadStart(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static void Append<T>(List<T> items, T item, int capacity)
    {
        items.Add(item);
        if (items.Count > capacity)
        {
            items.RemoveRange(0, items.Count - capacity);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _locators.Clear();
            _failures.Clear();
            _histories.Clear();
            _lastWindowTitle = null;
            _lastObservationUtc = null;
            _lastBatch = null;
        }
    }

    private static string BuildKey(int processId, string? windowTitle, UiInteractable element)
    {
        return string.Join(
            "|",
            processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            windowTitle ?? string.Empty,
            element.ControlType,
            element.AffordanceId,
            element.AutomationId ?? string.Empty,
            element.Name,
            element.RecommendedLocator);
    }

    private static LocatorMemoryMatch Score(
        LocatorMemoryEntry entry,
        string query,
        IReadOnlyList<string> terms)
    {
        var score = 0;
        List<string> reasons = new();
        if (string.Equals(entry.Name, query, StringComparison.OrdinalIgnoreCase))
        {
            score += 100;
            reasons.Add("exactName");
        }
        if (string.Equals(entry.AutomationId, query, StringComparison.OrdinalIgnoreCase))
        {
            score += 90;
            reasons.Add("exactAutomationId");
        }
        if (entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            score += 60;
            reasons.Add("nameContains");
        }
        if (entry.AutomationId?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
        {
            score += 50;
            reasons.Add("automationIdContains");
        }
        if (entry.RecommendedLocator.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            score += 40;
            reasons.Add("locatorContains");
        }

        foreach (string term in terms)
        {
            if (entry.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                entry.RecommendedLocator.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                entry.ControlType.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                score += 10;
            }
        }

        return new LocatorMemoryMatch(score, string.Join(", ", reasons.Distinct()), entry);
    }

    private static string[] SplitTerms(string query)
    {
        return query.Split(
            TermSeparators,
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    private void PruneLocators()
    {
        if (_locators.Count <= MaxEntries)
        {
            return;
        }

        foreach (string key in _locators.Values
            .OrderBy(entry => entry.LastSeenUtc)
            .Take(_locators.Count - MaxEntries)
            .Select(entry => entry.Key)
            .ToList())
        {
            _locators.Remove(key);
        }
    }
}
