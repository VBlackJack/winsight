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

using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// A located element together with the compact candidate descriptor used
/// for ambiguity and near-miss reporting.
/// </summary>
internal sealed record ElementMatch(
    AutomationElement Element,
    ElementCandidate Candidate,
    IntPtr WindowHandle);

/// <summary>
/// UIA root element for a visible top-level Win32 window.
/// </summary>
internal sealed record WindowRoot(
    AutomationElement Element,
    IntPtr Handle,
    string Title,
    int ProcessId);

/// <summary>
/// Outcome of a strict single-element lookup. Exactly one of
/// <see cref="Element"/> or <see cref="Error"/> is set; when an error is
/// caused by ambiguity or produces near-miss suggestions, the corresponding
/// candidates are attached so an agent can refine its locator in one step.
/// </summary>
internal sealed record ElementSearchResult(
    ElementMatch? Match,
    string? Error,
    IReadOnlyList<ElementCandidate>? Candidates,
    ElementLookupStatus Status = ElementLookupStatus.None,
    bool Complete = false)
{
    public bool Found => Match is not null;

    public AutomationElement? Element => Match?.Element;

    public static ElementSearchResult Success(ElementMatch match, bool complete) =>
        new(match, null, null, ElementLookupStatus.Found, complete);

    public static ElementSearchResult Failure(
        string error,
        IReadOnlyList<ElementCandidate>? candidates = null,
        ElementLookupStatus status = ElementLookupStatus.None,
        bool complete = false) =>
        new(null, error, candidates, status, complete);
}

/// <summary>
/// Locates elements across all top-level windows of a process. Lookups are
/// strict: when several elements match a locator without an explicit index,
/// the lookup fails and reports the candidates rather than silently picking
/// the first match.
/// </summary>
internal static class ElementFinder
{
    internal const string IndexWhileSilent =
        "An index is not reliable while a window of the process does not answer; " +
        "give windowTitle to search another window.";

    /// <summary>
    /// Top-level windows of the process, optionally narrowed to those whose
    /// title contains <paramref name="windowTitle"/> (case-insensitive).
    /// Enumeration goes through Win32 and roots each element at its handle,
    /// because UIA's desktop child listing omits owned windows (modal
    /// dialogs) and the owner's child listing omits them too.
    /// </summary>
    internal static IReadOnlyList<WindowRoot> ResolveWindows(
        UIA3Automation automation,
        int processId,
        string? windowTitle,
        WalkHealth health)
    {
        List<WindowRoot> windows = new();
        foreach ((IntPtr handle, string title) in NativeWindowEnumerator.VisibleTopLevelWindows(processId))
        {
            if (!string.IsNullOrEmpty(windowTitle) &&
                !title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (health.IsOnSilentThread(handle, WindowProbes.Native)) continue;
            try
            {
                using WindowReadGuard guard = new(handle, processId, health);
                windows.Add(new WindowRoot(guard.Read(() => automation.FromHandle(handle)), handle, title, processId));
            }
            catch (TargetNotRespondingException ex)
            {
                health.DropSilent(ex, handle, WindowProbes.Native);
            }
            catch (Exception ex) when (UiaFailures.IsTransient(ex))
            {
                // The window closed between enumeration and attachment.
                health.Drop(ex);
            }
        }
        return windows;
    }

    /// <summary>
    /// True when the window that a reader of a single window would take is not among
    /// those that answered: another one, such as a helper window of a second thread,
    /// must not be read in its place.
    /// </summary>
    internal static bool LacksPreferredWindow(
        int processId, string? windowTitle, IReadOnlyList<WindowRoot> answered, bool mainWindow = false)
    {
        List<(IntPtr Handle, string Title)> listed = NativeWindowEnumerator.VisibleTopLevelWindows(processId)
            .Where(w => string.IsNullOrEmpty(windowTitle) ||
                w.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (listed.Count == 0) return answered.Count == 0;
        IntPtr preferred = (mainWindow && string.IsNullOrEmpty(windowTitle)
            ? NativeWindowEnumerator.PreferMainWindow(processId, listed)
            : NativeWindowEnumerator.PreferPrimary(listed))[0].Handle;
        return answered.All(w => w.Handle != preferred);
    }

    /// <summary>
    /// Breadth-first search over the given windows, returning every element
    /// matching the locator (index criterion excluded).
    /// </summary>
    internal static List<ElementMatch> CollectMatches(
        IReadOnlyList<WindowRoot> windows,
        ElementLocator locator,
        WalkHealth? health = null,
        WindowProbes? probes = null)
    {
        health ??= new WalkHealth();
        probes ??= WindowProbes.Native;
        List<ElementMatch> matches = new();
        foreach (WindowRoot window in windows)
        {
            if (health.IsOnSilentThread(window.Handle, probes)) continue;
            string title = window.Title;
            try
            {
                using WindowReadGuard guard = new(window.Handle, window.ProcessId, health, probes);
                Queue<AutomationElement> queue = new();
                queue.Enqueue(window.Element);
                var visited = 0;
                while (queue.Count > 0)
                {
                    if (++visited > UiaDefaults.MaxTraversalNodes)
                    {
                        throw new InvalidOperationException(
                            $"UI Automation traversal exceeded {UiaDefaults.MaxTraversalNodes} nodes while locating {locator}. " +
                            "Narrow the locator or windowTitle.");
                    }

                    AutomationElement current = queue.Dequeue();
                    // An element that vanished mid-walk (closing popup) takes its branch with it.
                    // Owned dialogs can also appear below their owner's UIA root. Search
                    // them through their own HWND only, preserving identity and uniqueness.
                    if (!TryIsForeignWindow(current, window.Handle, health, out bool foreign) || foreign ||
                        !TryReadSnapshot(current, health, out (string AutomationId, string Name, string ClassName, string ControlType) snapshot))
                    {
                        continue;
                    }
                    (string automationId, string name, string className, string controlType) = snapshot;
                    // The subtree is searched only for an element the other criteria accept.
                    string[]? descendantTexts = null;
                    if (!string.IsNullOrEmpty(locator.DescendantText) &&
                        LocatorMatcher.Matches(
                            locator with { DescendantText = null }, automationId, name, className, controlType))
                    {
                        descendantTexts = FindDescendantText(current, locator.DescendantText, health) is { } found
                            ? [found]
                            : [];
                    }
                    if (LocatorMatcher.Matches(
                        locator,
                        automationId,
                        name,
                        className,
                        controlType,
                        descendantTexts))
                    {
                        LocatorScore score = LocatorMatcher.Score(
                            locator,
                            automationId,
                            name,
                            className,
                            controlType,
                            descendantTexts);
                        matches.Add(new ElementMatch(
                            current,
                            new ElementCandidate(
                                matches.Count,
                                automationId,
                                name,
                                controlType,
                                className,
                                title,
                                score.Score,
                                score.Reason),
                            window.Handle));
                    }
                    foreach (AutomationElement child in SafeChildren(current, health))
                    {
                        queue.Enqueue(child);
                    }
                }
            }
            catch (TargetNotRespondingException ex)
            {
                // What was read before the window fell silent stays.
                health.DropSilent(ex, window.Handle, probes);
            }
        }
        return matches;
    }

    /// <summary>
    /// Strict single-element lookup. Fails with candidate listings on
    /// ambiguity, and with near-miss suggestions when nothing matches.
    /// </summary>
    internal static ElementSearchResult FindSingle(
        UIA3Automation automation,
        int processId,
        ElementLocator locator,
        string? windowTitle = null)
    {
        if (locator.IsEmpty)
        {
            return ElementSearchResult.Failure(
                "Locator is empty: provide at least one of automationId, name, nameContains, descendantText, className, or controlType.");
        }

        WalkHealth health = new();
        IReadOnlyList<WindowRoot> windows = ResolveWindows(automation, processId, windowTitle, health);
        List<ElementMatch> matches = CollectMatches(windows, locator, health);
        return Conclude(processId, locator, windowTitle, windows, matches, health, WindowProbes.Native);
    }

    /// <summary>What the matches of a finished walk answer to a strict lookup.</summary>
    internal static ElementSearchResult Conclude(
        int processId,
        ElementLocator locator,
        string? windowTitle,
        IReadOnlyList<WindowRoot> windows,
        List<ElementMatch> matches,
        WalkHealth health,
        WindowProbes probes)
    {
        // Before any other answer: a silent window was neither missing nor searched, and is not read again.
        if (IsAnsweredBySilence(
            matches, locator.Index, matches.Count == 1 ? 0 : null, health, probes, WindowReadGuard.BusyProbeTimeoutMs))
        {
            string advice = locator.Index is null ? string.Empty : $" {IndexWhileSilent}";
            return ElementSearchResult.Failure(
                health.NotResponding!.Message + advice, status: ElementLookupStatus.WindowNotFound);
        }
        if (windows.Count == 0)
        {
            return ElementSearchResult.Failure(
                BuildNoWindowError(processId, windowTitle) + health.Describe(),
                status: ElementLookupStatus.WindowNotFound,
                complete: health.Complete);
        }

        ElementLookupStatus status = ElementProbe.Classify(windows.Count, matches.Count, locator.Index);
        if (status == ElementLookupStatus.None)
        {
            List<ElementCandidate> suggestions = CollectNearMisses(windows, locator);
            string suffix = suggestions.Count > 0
                ? $" Near matches: {DescribeCandidates(suggestions)}"
                : string.Empty;
            return ElementSearchResult.Failure(
                $"Element not found for locator {locator} in process {processId}.{suffix}{health.Describe()}",
                suggestions.Count > 0 ? suggestions : null,
                status,
                health.Complete);
        }

        if (status == ElementLookupStatus.IndexOutOfRange)
        {
            return ElementSearchResult.Failure(
                $"Locator index {locator.Index} is out of range: {matches.Count} element(s) matched. " +
                $"Candidates: {DescribeCandidates(Cap(matches))}",
                Cap(matches),
                status,
                health.Complete);
        }

        if (status == ElementLookupStatus.Ambiguous)
        {
            return ElementSearchResult.Failure(
                $"Locator {locator} matched {matches.Count} elements in process {processId}. " +
                $"Add 'index' (0-based) or narrow the locator. Candidates: {DescribeCandidates(Cap(matches))}",
                Cap(matches),
                status,
                health.Complete);
        }

        return ElementSearchResult.Success(matches[locator.Index ?? 0], health.Complete);
    }

    /// <summary>
    /// True when a silent window leaves a walk without an element it may read: nothing
    /// matched, an index was asked for (the missing matches would shift it), or the picked
    /// match is on a silent thread and its own window does not answer either.
    /// </summary>
    internal static bool IsAnsweredBySilence(
        IReadOnlyList<ElementMatch> matches,
        int? index,
        int? picked,
        WalkHealth health,
        WindowProbes probes,
        int probeTimeoutMs) =>
        health.NotResponding is not null &&
        (index is not null ||
            matches.Count == 0 ||
            (picked is int only &&
                health.IsOnSilentThread(matches[only].WindowHandle, probes) &&
                !probes.IsResponding(matches[only].WindowHandle, probeTimeoutMs)));

    private static string BuildNoWindowError(int processId, string? windowTitle)
    {
        List<(IntPtr Handle, string Title)> allWindows =
            NativeWindowEnumerator.VisibleTopLevelWindows(processId);
        if (string.IsNullOrEmpty(windowTitle) || allWindows.Count == 0)
        {
            return $"No top-level window found for process {processId}.";
        }

        string titles = string.Join(", ", allWindows.Select(w => $"\"{w.Title}\""));
        return $"No window of process {processId} has a title containing \"{windowTitle}\". " +
               $"Available titles: {titles}.";
    }

    private static List<ElementCandidate> CollectNearMisses(
        IReadOnlyList<WindowRoot> windows,
        ElementLocator locator)
    {
        // Suggestions only: what this second walk cannot read does not matter.
        WalkHealth health = new();
        List<ElementCandidate> nearMisses = new();
        foreach (WindowRoot window in windows)
        {
            string title = window.Title;
            if (health.IsOnSilentThread(window.Handle, WindowProbes.Native)) continue;
            try
            {
                using WindowReadGuard guard = new(window.Handle, window.ProcessId, health);
                Queue<AutomationElement> queue = new();
                queue.Enqueue(window.Element);
                var visited = 0;
                while (queue.Count > 0 && nearMisses.Count < UiaDefaults.MaxReportedCandidates)
                {
                    if (++visited > UiaDefaults.MaxTraversalNodes)
                    {
                        break;
                    }

                    AutomationElement current = queue.Dequeue();
                    if (!TryIsForeignWindow(current, window.Handle, health, out bool foreign) || foreign ||
                        !TryReadSnapshot(current, health, out (string AutomationId, string Name, string ClassName, string ControlType) snapshot))
                    {
                        continue;
                    }
                    (string automationId, string name, string className, string controlType) = snapshot;
                    if (LocatorMatcher.IsNearMiss(locator, automationId, name))
                    {
                        LocatorScore score = LocatorMatcher.Score(
                            locator,
                            automationId,
                            name,
                            className,
                            controlType);
                        nearMisses.Add(new ElementCandidate(
                            nearMisses.Count,
                            automationId,
                            name,
                            controlType,
                            className,
                            title,
                            score.Score,
                            score.Reason));
                    }
                    foreach (AutomationElement child in SafeChildren(current, health))
                    {
                        queue.Enqueue(child);
                    }
                }
            }
            catch (TargetNotRespondingException ex)
            {
                health.DropSilent(ex, window.Handle, WindowProbes.Native);
            }
        }
        return nearMisses;
    }

    // One provider call per timed read: the slow-read limit is for one call, not for their sum.
    private static bool TryIsForeignWindow(
        AutomationElement element, IntPtr windowHandle, WalkHealth health, out bool foreign)
    {
        foreign = false;
        if (!health.TryRead(() => element.Properties.ControlType.ValueOrDefault, out ControlType controlType))
        {
            return false;
        }
        if (controlType != ControlType.Window) return true;
        if (!health.TryRead(() => element.Properties.NativeWindowHandle.ValueOrDefault, out IntPtr handle))
        {
            return false;
        }
        foreign = NestedWindowRule.IsSeparateRoot(handle.ToInt64(), windowHandle.ToInt64(), WindowGeometry.RootOf);
        return true;
    }

    private static bool TryReadSnapshot(
        AutomationElement element,
        WalkHealth health,
        out (string AutomationId, string Name, string ClassName, string ControlType) snapshot)
    {
        snapshot = default;
        if (!health.TryRead(() => element.Properties.AutomationId.ValueOrDefault, out string? automationId) ||
            !health.TryRead(() => element.Properties.Name.ValueOrDefault, out string? name) ||
            !health.TryRead(() => element.Properties.ClassName.ValueOrDefault, out string? className) ||
            !health.TryRead(() => element.Properties.ControlType.ValueOrDefault, out ControlType controlType))
        {
            return false;
        }
        snapshot = (automationId ?? string.Empty, name ?? string.Empty, className ?? string.Empty, controlType.ToString());
        return true;
    }

    internal static string? FindDescendantText(AutomationElement element, string wanted, WalkHealth health) =>
        DescendantTextSearch.Find(
            element,
            current => SafeChildren(current, health),
            current => ReadTexts(current, health),
            wanted,
            UiaDefaults.MaxDescendantTextDepth,
            UiaDefaults.MaxTraversalNodes,
            health.Truncate);

    private static IEnumerable<string?> ReadTexts(AutomationElement element, WalkHealth health)
    {
        if (health.TryRead(() => element.Properties.Name.ValueOrDefault, out string? name))
        {
            yield return name;
        }
        if (!SafeUiaProperties.GetIsPassword(element) &&
            health.TryRead(() => element.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault, out string? value))
        {
            yield return value;
        }
    }

    private static AutomationElement[] SafeChildren(AutomationElement element, WalkHealth health) =>
        health.TryRead(element.FindAllChildren, out AutomationElement[] children)
            ? children
            : Array.Empty<AutomationElement>();

    private static List<ElementCandidate> Cap(List<ElementMatch> matches)
    {
        return matches
            .Take(UiaDefaults.MaxReportedCandidates)
            .Select(m => m.Candidate)
            .ToList();
    }

    private static string DescribeCandidates(IReadOnlyList<ElementCandidate> candidates)
    {
        return string.Join("; ", candidates.Select(c =>
            $"[{c.Index}] automationId=\"{c.AutomationId}\" name=\"{c.Name}\" controlType={c.ControlType} window=\"{c.WindowTitle}\""));
    }
}
