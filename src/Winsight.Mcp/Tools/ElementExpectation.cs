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
using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Mcp.Tools;

/// <summary>Reads the element an expectation is about and compares it. Every comparison sees the uncut text.</summary>
internal static class ElementExpectation
{
    public const string TargetGoneCode = "target_gone";
    public const string WindowRenamedCode = "window_renamed";

    public static (bool Passed, object? Evidence) Check(
        SceneServices services, int processId, SceneExpectation expect, SceneElement? actedElement, SceneCapture observed)
    {
        if (expect.Kind == ExpectationKinds.Absent) return CheckAbsent(services, processId, expect, observed);
        if (expect.Kind == ExpectationKinds.Exists) return CheckExists(services, processId, expect);
        if (expect.Locator is null)
        {
            ElementState? pinned;
            try
            {
                pinned = actedElement is null ? null : services.Driver.ReadPinned(processId, actedElement);
            }
            catch (TargetNotRespondingException ex)
            {
                // The element may well be there: its window did not say.
                return (false, new { code = TargetNotRespondingException.Code, message = ex.Message });
            }
            return pinned is null ? (false, new { code = TargetGoneCode }) : (Holds(expect, pinned), pinned);
        }
        OperationResult read = services.ElementState.Read(processId, expect.Locator, expect.WindowTitle);
        return read.Success && read.Data is ElementState state ? (Holds(expect, state), state) : (false, read);
    }

    private static (bool Passed, object? Evidence) CheckAbsent(
        SceneServices services, int processId, SceneExpectation expect, SceneCapture observed)
    {
        SceneCapture scene = services.Driver.CaptureMatching(processId, expect.WindowTitle, expect.Locator!);
        bool found = scene.Elements.Count > 0;
        // A window that lost the title was not searched.
        if (WindowExpectation.HasRenamed(observed, expect.WindowTitle, scene.Windows))
        {
            return (false, new { code = WindowRenamedCode, scene.Truncated, found });
        }
        return (!scene.Truncated && scene.Windows.Count > 0 && !found, new { scene.Truncated, found });
    }

    // Several matches still prove that the element exists.
    private static (bool Passed, object? Evidence) CheckExists(SceneServices services, int processId, SceneExpectation expect)
    {
        SceneCapture scene = services.Driver.CaptureMatching(processId, expect.WindowTitle, expect.Locator!);
        int count = scene.Elements.Count;
        if (count == 0)
        {
            // The reader says why: the titles seen, or the closest elements.
            OperationResult read = services.ElementState.Read(processId, expect.Locator!, expect.WindowTitle);
            return (read.Success, read.Success ? read.Data : read);
        }
        object? state = null;
        if (count == 1)
        {
            try
            {
                state = services.Driver.ReadPinned(processId, scene.Elements[0]);
            }
            catch (TargetNotRespondingException)
            {
                // The element was found; only its state stays unknown.
            }
        }
        return (true, state ?? new { count, scene.Truncated });
    }

    private static bool Holds(SceneExpectation expect, ElementState state)
    {
        if (expect.Kind == ExpectationKinds.ValueContains)
        {
            return state.Value?.Contains(expect.Expected!, StringComparison.Ordinal) == true;
        }
        if (expect.Kind == ExpectationKinds.NameContains)
        {
            return state.Name.Contains(expect.Expected!, StringComparison.Ordinal);
        }
        if (expect.Kind == ExpectationKinds.Toggle)
        {
            return ExpectationKinds.TryParseToggle(expect.Expected, out string? wanted) && state.ToggleState == wanted;
        }
        string? actual = expect.Kind switch
        {
            ExpectationKinds.Value => state.Value,
            ExpectationKinds.Name => state.Name,
            ExpectationKinds.Selected => state.IsSelected?.ToString().ToLowerInvariant(),
            ExpectationKinds.Focused => state.HasKeyboardFocus.ToString().ToLowerInvariant(),
            ExpectationKinds.Visible => state.IsVisible.ToString().ToLowerInvariant(),
            ExpectationKinds.SelectedItem => state.SelectedItem,
            _ => null,
        };
        return actual == expect.Expected;
    }
}
