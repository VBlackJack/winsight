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

/// <summary>A verified step left out of the history, by its position among the verified steps.</summary>
internal sealed record SkippedStep(int Index, string Reason);

/// <summary>
/// Keeps verified steps for save_verified_history_as_profile. A saved profile is
/// a file, so no typed text may be part of a kept step.
/// </summary>
internal static class VerifiedStepRecorder
{
    public const string ContainsTypedTextReason = "expected_contains_typed_text";

    // A shorter typed text inside a label is a coincidence; equal to it, it is not.
    private const int MinimumTracedLength = 4;

    // A reformatted fragment gives a typed text away only when it is at least 1/this of it.
    private const int MinimumFragmentShare = 2;

    public static void Record(SessionMemory memory, SceneStore.Entry entry, SceneElement node, SceneAction request)
    {
        if (node.Source != "uia") return;
        if (request.Expect.Kind is ExpectationKinds.AnyChange or ExpectationKinds.VisualChange) return;
        if (string.IsNullOrEmpty(node.Locator.AutomationId) && string.IsNullOrEmpty(node.Locator.Name)) return;
        if (request.Action is not ("activate" or "set_value" or "select" or "select_item" or "expand" or "collapse" or "scroll_into_view" or "focus" or "right_click" or "double_click")) return;

        int ordinal = memory.NextVerifiedStepOrdinal(entry.ProcessId);
        IReadOnlyList<string> typed = memory.GetTypedTexts(entry.ProcessId);
        // The title only narrows the search, so it is dropped instead of the step.
        string? title = Carries(typed, entry.Title) ? null : entry.Title;
        SceneExpectation expect = WithExplicitLocator(request.Expect, node.Locator, title);
        string? textParameter = request.Action == "set_value" ? $"text_{ordinal}" : null;
        string? expectedParameter = null;
        if (textParameter is not null && string.Equals(expect.Expected, request.Text, StringComparison.Ordinal))
        {
            expect = expect with { Expected = null };
            expectedParameter = textParameter;
        }

        // The field may show the text in another form, which no comparison can be sure to see.
        bool readsTypedField = textParameter is not null && expectedParameter is null &&
            expect.Kind is ExpectationKinds.Value or ExpectationKinds.ValueContains &&
            (request.Expect.Locator is null || VerifiedSceneTool.Matches(node, request.Expect.Locator));

        if (readsTypedField || QuotesTypedText(typed, expect) ||
            Carries(typed, expect.Locator?.Name, expect.WindowTitle, node.Locator.Name, request.ItemName))
        {
            memory.SkipVerifiedStep(entry.ProcessId, new SkippedStep(ordinal - 1, ContainsTypedTextReason));
            return;
        }

        memory.RecordVerifiedStep(entry.ProcessId, new ProfileStep(
            node.Locator, request.Action, expect, TextParameter: textParameter, ItemName: request.ItemName,
            WindowTitle: title, ExpectedParameter: expectedParameter));
    }

    /// <summary>
    /// A stored expectation names its element and window, so that it can be found
    /// again in another run. It keeps no locator when only a name the action may
    /// change would designate the element: the run then reads the acted one.
    /// </summary>
    public static SceneExpectation WithExplicitLocator(
        SceneExpectation expect, ElementLocator target, string? windowTitle) =>
        expect.Locator is null && expect.CssSelector is null && ExpectationKinds.MayOmitLocator(expect.Kind) &&
        !MayLoseItsName(expect, target)
            ? expect with { Locator = target, WindowTitle = expect.WindowTitle ?? windowTitle }
            : expect;

    private static bool MayLoseItsName(SceneExpectation expect, ElementLocator target) =>
        string.IsNullOrEmpty(target.AutomationId) &&
        (expect.Kind == ExpectationKinds.NameContains ||
         (expect.Kind == ExpectationKinds.Name && !string.Equals(expect.Expected, target.Name, StringComparison.Ordinal)));

    // A part of a typed text gives it away as much as the whole of it.
    private static bool QuotesTypedText(IReadOnlyList<string> typed, SceneExpectation expect)
    {
        if (expect.Expected is not { } expected) return false;
        if (expect.Kind is ExpectationKinds.Selected or ExpectationKinds.Toggle or
            ExpectationKinds.Focused or ExpectationKinds.Visible) return false;
        return typed.Any(text => Quotes(expected, text) ||
            (expected.Length >= MinimumTracedLength && text.Contains(expected, StringComparison.Ordinal)) ||
            QuotesReformattedText(text, expected));
    }

    // A very short typed text inside a longer word or number is a coincidence: it counts when it
    // is the whole expected text, or stands alone in it.
    private static bool Quotes(string expected, string text) =>
        text.Length >= MinimumTracedLength
            ? expected.Contains(text, StringComparison.Ordinal)
            : string.Equals(expected, text, StringComparison.Ordinal) ||
              (text.Any(char.IsLetterOrDigit) && StandsAlone(expected, text));

    private static bool StandsAlone(string expected, string text)
    {
        for (int at = expected.IndexOf(text, StringComparison.Ordinal);
             at >= 0;
             at = expected.IndexOf(text, at + 1, StringComparison.Ordinal))
        {
            int end = at + text.Length;
            if ((at == 0 || !char.IsLetterOrDigit(expected[at - 1])) &&
                (end == expected.Length || !char.IsLetterOrDigit(expected[end])))
            {
                return true;
            }
        }
        return false;
    }

    // Masks, casing and line endings: only letters and digits are compared, and only
    // when the typed text has enough of them to be told apart.
    private static bool QuotesReformattedText(string typed, string expected)
    {
        string typedCore = LettersAndDigits(typed);
        if (typedCore.Length < MinimumTracedLength) return false;
        string expectedCore = LettersAndDigits(expected);
        return expectedCore.Contains(typedCore, StringComparison.OrdinalIgnoreCase) ||
            (expectedCore.Length >= MinimumTracedLength &&
             expectedCore.Length * MinimumFragmentShare >= typedCore.Length &&
             typedCore.Contains(expectedCore, StringComparison.OrdinalIgnoreCase));
    }

    private static string LettersAndDigits(string text) => string.Concat(text.Where(char.IsLetterOrDigit));

    private static bool Carries(IReadOnlyList<string> typed, params string?[] fields) =>
        fields.Any(field => field is not null && typed.Any(text =>
            string.Equals(field, text, StringComparison.Ordinal) ||
            (text.Length >= MinimumTracedLength && field.Contains(text, StringComparison.Ordinal))));
}
