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
using System.Text.Json.Serialization;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

/// <summary>The size of a diff written beside a compact observation. The diff itself is not changed.</summary>
internal static class SceneDiffBudget
{
    internal const int Characters = 4_000;
    internal const int NameCharacters = 80;

    private const char Quote = '"';

    /// <summary>As many lines of each list as fit, in turn, and how many were left out.</summary>
    public static object Bound(VerifiedSceneTool.SceneDiff diff)
    {
        string[][] lists =
        [
            diff.WindowsAdded.Select(Cut).ToArray(),
            diff.WindowsRemoved.Select(Cut).ToArray(),
            diff.ElementsAdded.Select(CutName).ToArray(),
            diff.ElementsRemoved.Select(CutName).ToArray(),
            diff.ElementsChanged.Select(CutName).ToArray(),
        ];
        List<string>[] kept = lists.Select(_ => new List<string>()).ToArray();
        // Measured with every count at its largest, so that the final ones always fit.
        int length = JsonSerializer.Serialize(Write(diff, kept, lists.Select(l => l.Length).ToArray()), JsonOptions.Default).Length;
        bool[] full = new bool[lists.Length];
        for (int line = 0; line < lists.Max(l => l.Length) && full.Contains(false); line++)
        {
            for (int i = 0; i < lists.Length; i++)
            {
                if (full[i] || line >= lists[i].Length) continue;
                // One more for the separator.
                int cost = JsonSerializer.Serialize(lists[i][line], JsonOptions.Default).Length + 1;
                full[i] = length + cost > Characters;
                if (full[i]) continue;
                length += cost;
                kept[i].Add(lists[i][line]);
            }
        }
        return Write(diff, kept, lists.Select((l, i) => l.Length - kept[i].Count).ToArray());
    }

    /// <summary>The number of lines of each list.</summary>
    public static object Count(VerifiedSceneTool.SceneDiff diff) => new DiffCounts(
        diff.WindowsAdded.Count, diff.WindowsRemoved.Count, diff.ElementsAdded.Count,
        diff.ElementsRemoved.Count, diff.ElementsChanged.Count, diff.HasChanges);

    private static BoundedDiff Write(VerifiedSceneTool.SceneDiff diff, List<string>[] kept, int[] omitted) => new(
        kept[0], kept[1], kept[2], kept[3], kept[4], diff.HasChanges,
        omitted.All(count => count == 0)
            ? null
            : new OmittedLines(omitted[0], omitted[1], omitted[2], omitted[3], omitted[4]));

    // An element line holds its name between the first and the last quote.
    private static string CutName(string line)
    {
        int open = line.IndexOf(Quote, StringComparison.Ordinal);
        int close = line.LastIndexOf(Quote);
        if (open < 0 || close - open - 1 <= NameCharacters) return line;
        return line[..(open + 1)] + Cut(line[(open + 1)..close]) + line[close..];
    }

    private static string Cut(string text)
    {
        if (text.Length <= NameCharacters) return text;
        // Never half of a surrogate pair.
        return text[..(char.IsHighSurrogate(text[NameCharacters - 1]) ? NameCharacters - 1 : NameCharacters)];
    }

    private sealed record BoundedDiff(
        IReadOnlyList<string> WindowsAdded, IReadOnlyList<string> WindowsRemoved,
        IReadOnlyList<string> ElementsAdded, IReadOnlyList<string> ElementsRemoved,
        IReadOnlyList<string> ElementsChanged, bool HasChanges,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OmittedLines? Omitted);

    private sealed record OmittedLines(
        int WindowsAdded, int WindowsRemoved, int ElementsAdded, int ElementsRemoved, int ElementsChanged);

    private sealed record DiffCounts(
        int WindowsAdded, int WindowsRemoved, int ElementsAdded, int ElementsRemoved, int ElementsChanged, bool HasChanges);
}
