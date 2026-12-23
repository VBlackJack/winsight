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

using Winsight.Core.Models;

namespace Winsight.Mcp.Tools;

/// <summary>Expectations that only mean something for a window the source observation really saw.</summary>
internal static class WindowExpectation
{
    public const string NotObservedCode = "expect_window_not_observed";

    private const string ClosedNotObservedMessage =
        NotObservedCode + ": the observation has no window with exactly this title, so its closing cannot be proved.";

    private const string AbsentNotObservedMessage =
        NotObservedCode + ": the observation has no window whose title contains this text, so an absence in it cannot be proved.";

    private const string ChangeNotObservedMessage =
        NotObservedCode + ": the observation has not read a window whose title contains this text, so a change in it cannot be seen.";

    /// <summary>Why the expectation cannot be checked against this observation, else null.</summary>
    public static OperationResult? Refusal(SceneCapture observed, SceneExpectation expect, string? observedTitle = null)
    {
        string? message = expect.Kind switch
        {
            ExpectationKinds.WindowClosed when ObservedHandles(observed, expect.WindowTitle).Count == 0 =>
                ClosedNotObservedMessage,
            ExpectationKinds.Absent when expect.CssSelector is null && !string.IsNullOrEmpty(expect.WindowTitle) &&
                !observed.Windows.Any(w => w.Title.Contains(expect.WindowTitle, StringComparison.OrdinalIgnoreCase)) =>
                AbsentNotObservedMessage,
            ExpectationKinds.AnyChange when Scope(observed, expect.WindowTitle, observedTitle) is { Count: 0 } =>
                ChangeNotObservedMessage,
            _ => null,
        };
        return message is null
            ? null
            : OperationResult.FailureWith(
                message, new { code = NotObservedCode, windows = observed.Windows.Select(w => w.Title).ToArray() });
    }

    /// <summary>
    /// The observed windows whose title contains <paramref name="titlePart"/> and that
    /// the observation's own window filter let in; null when there is no title.
    /// </summary>
    public static IReadOnlySet<long>? Scope(SceneCapture observed, string? titlePart, string? observedTitle) =>
        string.IsNullOrEmpty(titlePart)
            ? null
            : observed.Windows
                .Where(w => w.Title.Contains(titlePart, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrEmpty(observedTitle) || w.Title.Contains(observedTitle, StringComparison.OrdinalIgnoreCase)))
                .Select(w => w.WindowHandle)
                .ToHashSet();

    /// <summary>
    /// True when every window that carried the title at observation time is gone.
    /// A renamed window keeps its handle, so it is not closed.
    /// </summary>
    public static bool IsClosed(SceneCapture observed, string? title, IReadOnlyList<WindowDescriptor> current)
    {
        HashSet<long> handles = ObservedHandles(observed, title);
        return handles.Count > 0 && !current.Any(w => handles.Contains(w.WindowHandle));
    }

    /// <summary>True when a window whose title contained the text is still there without it.</summary>
    public static bool HasRenamed(SceneCapture observed, string? titlePart, IReadOnlyList<WindowDescriptor> current)
    {
        if (string.IsNullOrEmpty(titlePart)) return false;
        HashSet<long> handles = observed.Windows
            .Where(w => w.Title.Contains(titlePart, StringComparison.OrdinalIgnoreCase))
            .Select(w => w.WindowHandle)
            .ToHashSet();
        return current.Any(w => handles.Contains(w.WindowHandle) &&
            !w.Title.Contains(titlePart, StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<long> ObservedHandles(SceneCapture observed, string? title) =>
        observed.Windows
            .Where(w => string.Equals(w.Title, title, StringComparison.Ordinal))
            .Select(w => w.WindowHandle)
            .ToHashSet();
}
