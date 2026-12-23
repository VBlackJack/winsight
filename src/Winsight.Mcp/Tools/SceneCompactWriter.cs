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

using System.Globalization;
using System.Text.Json;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

/// <summary>
/// Writes an observation as one row of cells per element, under its window. Only the
/// serialized shape differs: the stored observation keeps every element and its ref.
/// </summary>
internal static class SceneCompactWriter
{
    internal const int OutputBudget = 40_000;
    internal const string OutputBudgetReason = "output_budget";

    private const string NarrowHint =
        "Rows were cut to fit the output budget. Narrow the read with windowTitle, filterText or actionableOnly=true.";

    private static readonly string[] Columns = ["ref", "role", "name", "value", "id", "actions", "state"];

    // Every element with bounds has these, so a row does not repeat them.
    private static readonly string[] CommonActions =
        [SceneActionability.ActionDragTo, SceneActionability.ActionRightClick, SceneActionability.ActionDoubleClick];

    private static readonly string Note =
        "Trailing empty cells are dropped. Elements with bounds, password fields excepted, also accept " + string.Join(", ", CommonActions) +
        " (OCR and vision targets list their own). State lists only what differs from normal.";

    /// <summary>The observation in the format its capture filter asks for.</summary>
    public static object Shape(SceneStore.Entry entry) =>
        entry.EffectiveFilter.Compact ? Write(entry) : entry;

    private static Observation Write(SceneStore.Entry entry)
    {
        SceneCapture capture = entry.Capture;
        List<SceneElement> shown = capture.Elements.Where(HasSomethingToSay).ToList();
        List<Window> windows = WindowsOf(capture, shown);
        List<(Window Window, SceneElement Element, string[] Row)> rows = windows
            .SelectMany(window => shown
                .Where(element => element.Window.Handle == window.WindowHandle)
                // Without bounds there is no position to read in: those come last.
                .OrderBy(element => element.Bounds.Width <= 0 || element.Bounds.Height <= 0)
                .ThenBy(element => element.Bounds.Top)
                .ThenBy(element => element.Bounds.Left)
                .Select(element => (window, element, RowOf(element))))
            .ToList();

        Observation whole = new(entry.Id, entry.ProcessId, entry.ProcessStart, entry.Title, entry.Expires,
            new Capture(windows, Columns, Note, capture.Elements.Count - shown.Count,
                capture.Truncated, capture.TruncationReason, null, capture.Source, capture.DocumentIdentity,
                capture.SurfaceHint, capture.MatchingProfiles, capture.IntegrityWarning));
        List<int> costs = rows.Select(row => LengthOf(row.Row) + 1).ToList();
        if (LengthOf(OperationResult.OkWith(whole)) + costs.Sum() <= OutputBudget)
        {
            foreach ((Window window, _, string[] row) in rows) window.Rows.Add(row);
            return whole;
        }

        Observation cut = whole with
        {
            Capture = whole.Capture with { Truncated = true, TruncationReason = OutputBudgetReason, NarrowWith = NarrowHint },
        };
        // The located target is what its reply is for: its room is taken before any other row's.
        int length = LengthOf(OperationResult.OkWith(cut)) +
            costs.Where((_, i) => IsLocated(rows[i].Element)).Sum();
        bool full = false;
        for (int i = 0; i < rows.Count; i++)
        {
            if (!IsLocated(rows[i].Element))
            {
                full = full || length + costs[i] > OutputBudget;
                if (full) continue;
                length += costs[i];
            }
            rows[i].Window.Rows.Add(rows[i].Row);
        }
        return cut;
    }

    // Only a vision target carries a confidence.
    private static bool IsLocated(SceneElement element) => element.Confidence is not null;

    private static int LengthOf(object value) => JsonSerializer.Serialize(value, JsonOptions.Default).Length;

    private static bool HasSomethingToSay(SceneElement element) =>
        element.Name.Length > 0 || !string.IsNullOrEmpty(element.Value) || element.Actions.Any(IsSpecific);

    private static bool IsSpecific(string action) => !CommonActions.Contains(action, StringComparer.Ordinal);

    private static List<Window> WindowsOf(SceneCapture capture, IReadOnlyList<SceneElement> shown)
    {
        List<Window> windows = capture.Windows
            .Select(w => new Window(w.WindowHandle, w.Title, w.Kind, w.IsModal, w.IsForeground, w.X, w.Y, w.Width, w.Height, []))
            .ToList();
        // An element must not vanish because its window left the list during the walk.
        foreach (WindowIdentity identity in shown.Select(e => e.Window).DistinctBy(w => w.Handle))
        {
            if (windows.Any(w => w.WindowHandle == identity.Handle)) continue;
            windows.Add(new Window(identity.Handle, null, null, null, null,
                identity.Bounds.Left, identity.Bounds.Top, identity.Bounds.Width, identity.Bounds.Height, []));
        }
        return windows;
    }

    private static string[] RowOf(SceneElement element)
    {
        // An OCR target accepts only what it lists, so its pointer actions are not common ones.
        IEnumerable<string> actions = element.Source == "uia" ? element.Actions.Where(IsSpecific) : element.Actions;
        string[] cells =
        [
            element.Ref,
            element.Role,
            element.Name,
            element.Value ?? string.Empty,
            element.Locator.AutomationId ?? string.Empty,
            string.Join(",", actions),
            StateOf(element),
        ];
        int count = cells.Length;
        while (count > 0 && cells[count - 1].Length == 0) count--;
        return cells[..count];
    }

    private static string StateOf(SceneElement element)
    {
        List<string> state = new();
        if (!element.Enabled) state.Add("disabled");
        if (!element.Visible) state.Add("offscreen");
        if (element.Selected == true) state.Add("selected");
        if (element.Focused) state.Add("focused");
        if (element.ToggleState is { } toggle && toggle != "Off") state.Add("toggle:" + toggle);
        if (element.ExpandCollapseState == "Expanded") state.Add("expanded");
        if (element.ExpandCollapseState == "PartiallyExpanded") state.Add("partially_expanded");
        if (element.NameLength is int name) state.Add("name:" + name.ToString(CultureInfo.InvariantCulture));
        if (element.ValueLength is int value) state.Add("value:" + value.ToString(CultureInfo.InvariantCulture));
        if (element.Confidence is double confidence) state.Add("confidence:" + confidence.ToString(CultureInfo.InvariantCulture));
        return string.Join(",", state);
    }

    private sealed record Observation(
        string Id, int ProcessId, long ProcessStart, string? Title, DateTimeOffset Expires, Capture Capture);

    private sealed record Capture(
        IReadOnlyList<Window> Windows, IReadOnlyList<string> Columns, string Note, int OmittedElements,
        bool Truncated, string? TruncationReason, string? NarrowWith, string Source, string? DocumentIdentity,
        string? SurfaceHint, IReadOnlyList<string>? MatchingProfiles, string? IntegrityWarning);

    private sealed record Window(
        long WindowHandle, string? Title, string? Kind, bool? IsModal, bool? IsForeground,
        int X, int Y, int Width, int Height, List<string[]> Rows);
}
