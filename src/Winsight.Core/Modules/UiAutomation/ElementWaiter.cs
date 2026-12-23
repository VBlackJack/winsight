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
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Polls the UIA tree until a condition on a locator is satisfied or a
/// timeout elapses. This is the synchronization primitive that removes
/// "clicked before the UI was ready" flakiness from agent-driven tests.
/// </summary>
public sealed class ElementWaiter
{
    private readonly Func<ElementLocator, WaitCondition, PollResult>? _probe;

    public ElementWaiter()
    {
    }

    /// <summary>Replaces the live UIA walk by a scripted one in tests.</summary>
    internal ElementWaiter(Func<ElementLocator, WaitCondition, PollResult> probe) => _probe = probe;

    /// <summary>
    /// Wait until <paramref name="condition"/> holds for the locator.
    /// Null timeout/poll interval fall back to <see cref="UiaDefaults"/>.
    /// Returns a <see cref="WaitOutcome"/> payload either way; the result is
    /// a failure when the timeout elapses first. <paramref name="expectedValue"/>
    /// carries the text for value_* and name_* conditions (a regular expression
    /// for name_matches); <paramref name="expectedCount"/> and
    /// <paramref name="childControlType"/> drive child_count.
    /// <paramref name="maxWaitMs"/> ends the wait before its timeout without
    /// changing what the arguments mean (batch budget, call cap).
    /// </summary>
    public OperationResult Wait(
        int processId,
        ElementLocator locator,
        WaitCondition condition,
        int? timeoutMs = null,
        int? pollIntervalMs = null,
        string? windowTitle = null,
        string? expectedValue = null,
        int? stableForMs = null,
        int? expectedCount = null,
        string? childControlType = null,
        int? maxWaitMs = null,
        CancellationToken cancellationToken = default)
    {
        if (Validate(locator, condition, timeoutMs, pollIntervalMs, expectedValue, stableForMs, expectedCount)
            is { } invalid)
        {
            return OperationResult.Failure(invalid);
        }

        int timeout = timeoutMs ?? UiaDefaults.ResolveWaitTimeoutMs();
        int pollInterval = pollIntervalMs ?? UiaDefaults.DefaultPollIntervalMs;
        Regex? namePattern = condition == WaitCondition.NameMatches ? NamePattern(expectedValue!) : null;
        WaitExpectation expectation = new(expectedValue, namePattern, expectedCount, childControlType);

        using UIA3Automation? automation = _probe is null ? UiaClient.Create() : null;
        Stopwatch stopwatch = Stopwatch.StartNew();
        ElementStateStabilityTracker stabilityTracker = new();
        bool walkCompleted = false;

        int limit = maxWaitMs is int cap && cap < timeout ? cap : timeout;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PollResult poll = _probe?.Invoke(locator, condition) ?? EvaluateOnce(
                automation!,
                processId,
                locator,
                condition,
                windowTitle,
                expectation);
            if (poll.StrictError is not null)
            {
                return OperationResult.FailureWith(poll.StrictError, poll.Candidates);
            }
            walkCompleted |= poll.Complete;
            if (condition == WaitCondition.StableFor)
            {
                if (stabilityTracker.Observe(poll.State, stopwatch.ElapsedMilliseconds, stableForMs!.Value))
                {
                    return OperationResult.OkWith(new WaitOutcome(
                        condition.ToString(), ConditionMet: true, stopwatch.ElapsedMilliseconds, poll.MatchCount, poll.State));
                }
            }
            // A walk that lost a branch cannot prove that nothing matches.
            else if (poll.ConditionMet && (poll.Complete || condition != WaitCondition.NotExists))
            {
                return OperationResult.OkWith(new WaitOutcome(
                    condition.ToString(), ConditionMet: true, stopwatch.ElapsedMilliseconds, poll.MatchCount, poll.State,
                    poll.ChildCount));
            }
            if (stopwatch.ElapsedMilliseconds >= limit)
            {
                return OperationResult.FailureWith(
                    $"Condition '{condition}' not met for locator {locator} in process {processId} " +
                    $"after {stopwatch.ElapsedMilliseconds} ms ({poll.MatchCount} match(es) on last poll).{poll.Health}" +
                    (walkCompleted || condition != WaitCondition.NotExists
                        ? string.Empty
                        : " The UI Automation walk never completed, so absence could not be established."),
                    new WaitOutcome(
                        condition.ToString(), ConditionMet: false, stopwatch.ElapsedMilliseconds, poll.MatchCount, poll.State,
                        poll.ChildCount));
            }
            _ = cancellationToken.WaitHandle.WaitOne(
                (int)Math.Clamp(limit - stopwatch.ElapsedMilliseconds, 1, pollInterval));
        }
    }

    /// <summary>
    /// Why these arguments cannot describe a wait, or null when they can. A tool
    /// that acts before waiting calls it first, so a bad wait sends no input.
    /// </summary>
    public static string? Validate(
        ElementLocator locator,
        WaitCondition condition,
        int? timeoutMs,
        int? pollIntervalMs,
        string? expectedValue,
        int? stableForMs,
        int? expectedCount)
    {
        if (locator.IsEmpty)
        {
            return "Locator is empty: provide at least one of automationId, name, nameContains, descendantText, className, or controlType.";
        }

        int timeout = timeoutMs ?? UiaDefaults.ResolveWaitTimeoutMs();
        if (timeout <= 0 || timeout > UiaDefaults.MaxWaitTimeoutMs)
        {
            return $"timeoutMs must be between 1 and {UiaDefaults.MaxWaitTimeoutMs}.";
        }

        if (pollIntervalMs is int poll && poll < UiaDefaults.MinPollIntervalMs)
        {
            return $"pollIntervalMs must be at least {UiaDefaults.MinPollIntervalMs}.";
        }
        if (condition is WaitCondition.ValueEquals or WaitCondition.ValueContains
                or WaitCondition.NameEquals or WaitCondition.NameContains or WaitCondition.NameMatches &&
            expectedValue is null)
        {
            return $"expectedValue is required for condition '{condition}'.";
        }
        if (condition == WaitCondition.NameMatches)
        {
            try
            {
                _ = NamePattern(expectedValue!);
            }
            catch (ArgumentException ex)
            {
                return $"expectedValue is not a valid regular expression for name_matches: {ex.Message}";
            }
        }
        if (condition == WaitCondition.ChildCount && expectedCount is not >= 0)
        {
            return "expectedCount (0 or more) is required for condition 'ChildCount'.";
        }
        if (condition == WaitCondition.StableFor)
        {
            if (stableForMs is null)
            {
                return "stableForMs is required for condition 'StableFor'.";
            }
            if (stableForMs <= 0 || stableForMs > timeout)
            {
                return $"stableForMs must be between 1 and timeoutMs ({timeout}).";
            }
        }
        return null;
    }

    private static Regex NamePattern(string expression) =>
        new(expression, RegexOptions.CultureInvariant, WaitConditionEvaluator.NamePatternTimeout);

    internal sealed record PollResult(
        bool ConditionMet,
        int MatchCount,
        ElementState? State,
        string? StrictError = null,
        IReadOnlyList<ElementCandidate>? Candidates = null,
        int? ChildCount = null,
        string Health = "",
        bool Complete = true);

    internal sealed record WaitExpectation(
        string? Text,
        Regex? NamePattern,
        int? Count,
        string? ChildControlType);

    private static PollResult EvaluateOnce(
        UIA3Automation automation,
        int processId,
        ElementLocator locator,
        WaitCondition condition,
        string? windowTitle,
        WaitExpectation expectation)
    {
        WalkHealth health = new();
        List<ElementMatch> matches;
        ElementLookupStatus status;
        try
        {
            IReadOnlyList<WindowRoot> windows =
                ElementFinder.ResolveWindows(automation, processId, windowTitle, health);
            matches = ElementFinder.CollectMatches(windows, locator, health);
            status = ElementProbe.Classify(windows.Count, matches.Count, locator.Index);
        }
        catch (Exception ex) when (UiaFailures.IsTransient(ex))
        {
            // The UI mutated mid-walk (window closing, popup tearing down).
            // Treat as an unmet condition and let the next poll retry.
            health.Drop(ex);
            return new PollResult(ConditionMet: false, MatchCount: 0, State: null, Health: health.Describe(), Complete: false);
        }
        return Conclude(
            processId, locator, condition, expectation, matches, status, health, WindowProbes.Native);
    }

    /// <summary><see cref="Judge"/> under the guard of the window of the match it reads.</summary>
    internal static PollResult Conclude(
        int processId,
        ElementLocator locator,
        WaitCondition condition,
        WaitExpectation expectation,
        List<ElementMatch> matches,
        ElementLookupStatus status,
        WalkHealth health,
        WindowProbes probes)
    {
        // Exists reads the first of several matches; the other conditions need a unique one.
        int? picked = locator.Index ?? (matches.Count == 1 || condition == WaitCondition.Exists ? 0 : null);
        // No second limit is paid on a window already known to be silent.
        // A short probe: the next poll asks again.
        if (ElementFinder.IsAnsweredBySilence(
            matches, locator.Index, picked, health, probes, WindowReadGuard.ProbeTimeoutMs))
        {
            string advice = locator.Index is null ? string.Empty : $" {ElementFinder.IndexWhileSilent}";
            return new PollResult(
                ConditionMet: false, matches.Count, State: null, Health: health.Describe() + advice,
                Complete: false);
        }
        try
        {
            using WindowReadGuard? guard = picked is int index && index >= 0 && index < matches.Count
                ? new WindowReadGuard(matches[index].WindowHandle, processId, health, probes)
                : null;
            return Judge(processId, locator, condition, expectation, matches, status, health);
        }
        catch (TargetNotRespondingException ex)
        {
            health.Drop(ex);
            return new PollResult(
                ConditionMet: false, matches.Count, State: null, Health: health.Describe(), Complete: false);
        }
    }

    /// <summary>What one walk says about the condition.</summary>
    internal static PollResult Judge(
        int processId,
        ElementLocator locator,
        WaitCondition condition,
        WaitExpectation expectation,
        List<ElementMatch> matches,
        ElementLookupStatus status,
        WalkHealth health)
    {
        // Nothing found while a window was silent: neither present nor absent.
        if (matches.Count == 0 && health.NotResponding is not null)
        {
            return new PollResult(
                ConditionMet: false, MatchCount: 0, State: null, Health: health.Describe(), Complete: false);
        }
        int totalMatches = matches.Count;

        if (locator.Index is int index)
        {
            matches = index >= 0 && index < matches.Count
                ? new List<ElementMatch> { matches[index] }
                : new List<ElementMatch>();
        }

        switch (condition)
        {
            case WaitCondition.Exists:
                return matches.Count >= 1
                    ? new PollResult(true, matches.Count, ElementStateReader.BuildState(matches[0]))
                    : new PollResult(false, 0, null, Health: health.Describe());

            case WaitCondition.NotExists:
                return new PollResult(
                    status is ElementLookupStatus.None or ElementLookupStatus.WindowNotFound,
                    totalMatches,
                    null,
                    Health: health.Describe(),
                    Complete: health.Complete);

            case WaitCondition.Enabled:
            case WaitCondition.Visible:
            case WaitCondition.ValueEquals:
            case WaitCondition.ValueContains:
            case WaitCondition.StableFor:
            case WaitCondition.NameEquals:
            case WaitCondition.NameContains:
            case WaitCondition.NameMatches:
            case WaitCondition.ChildCount:
                if (matches.Count > 1)
                {
                    return new PollResult(
                        false, matches.Count, null,
                        $"Locator {locator} matched {matches.Count} elements in process {processId}; " +
                        $"'{condition}' requires a unique match. Add 'index' or narrow the locator.",
                        matches.Take(UiaDefaults.MaxReportedCandidates).Select(m => m.Candidate).ToList());
                }
                if (matches.Count == 0)
                {
                    return new PollResult(false, 0, null, Health: health.Describe());
                }
                ElementState state;
                int? childCount = null;
                try
                {
                    state = ElementStateReader.BuildState(matches[0]);
                    if (condition == WaitCondition.ChildCount)
                    {
                        // A slow and empty list is not a count of zero.
                        WalkHealth childHealth = new();
                        if (!childHealth.TryRead(matches[0].Element.FindAllChildren, out AutomationElement[] children) ||
                            !childHealth.Complete)
                        {
                            return new PollResult(false, 1, null, Health: childHealth.Describe(), Complete: false);
                        }
                        // One provider call per timed read.
                        List<string> types = new(children.Length);
                        foreach (AutomationElement child in children)
                        {
                            if (!childHealth.TryRead(
                                () => child.Properties.ControlType.ValueOrDefault.ToString(), out string type))
                            {
                                return new PollResult(false, 1, null, Health: childHealth.Describe(), Complete: false);
                            }
                            types.Add(type);
                        }
                        childCount = WaitConditionEvaluator.CountChildren(types, expectation.ChildControlType);
                    }
                }
                catch (Exception ex) when (UiaFailures.IsTransient(ex))
                {
                    // The element changed while it was read; retry on the next poll.
                    health.Drop(ex);
                    return new PollResult(false, 1, null, Health: health.Describe());
                }
                bool met = condition switch
                {
                    WaitCondition.Enabled => state.IsEnabled,
                    WaitCondition.Visible => state.IsVisible,
                    WaitCondition.ValueEquals or WaitCondition.ValueContains =>
                        WaitConditionEvaluator.ValueMatches(condition, state.Value, expectation.Text!),
                    WaitCondition.NameEquals or WaitCondition.NameContains or WaitCondition.NameMatches =>
                        WaitConditionEvaluator.NameMatches(condition, state.Name, expectation.Text!, expectation.NamePattern),
                    WaitCondition.ChildCount => childCount == expectation.Count,
                    WaitCondition.StableFor => true,
                    _ => false,
                };
                return new PollResult(met, 1, state, ChildCount: childCount);

            default:
                return new PollResult(false, matches.Count, null,
                    $"Unsupported wait condition '{condition}'.");
        }
    }
}
