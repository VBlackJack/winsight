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
using FlaUI.UIA3;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Reads the observable state of a located element so tests can assert
/// against the UI without attaching a debugger or reading managed memory.
/// </summary>
public sealed class ElementStateReader
{
    /// <summary>
    /// Locate a single element (strict) and return its
    /// <see cref="ElementState"/> snapshot wrapped in an OperationResult.
    /// </summary>
    public OperationResult Read(int processId, ElementLocator locator, string? windowTitle = null) =>
        Probe(processId, locator, windowTitle).Result;

    /// <summary><see cref="Read"/> with what the lookup established, to decide absence.</summary>
    public ElementProbe Probe(int processId, ElementLocator locator, string? windowTitle = null)
    {
        using UIA3Automation automation = UiaClient.Create();
        ElementSearchResult search = ElementFinder.FindSingle(automation, processId, locator, windowTitle);
        if (!search.Found)
        {
            return new ElementProbe(
                OperationResult.FailureWith(search.Error!, search.Candidates), search.Status, search.Complete);
        }
        try
        {
            using WindowReadGuard guard = new(search.Match!.WindowHandle, processId);
            return new ElementProbe(
                OperationResult.OkWith(BuildState(search.Match)), search.Status, search.Complete);
        }
        catch (TargetNotRespondingException ex)
        {
            return new ElementProbe(OperationResult.Failure(ex.Message), search.Status, Complete: false);
        }
    }

    /// <summary>
    /// Build a state snapshot from a live match. Pattern-backed fields are
    /// null when the element does not support the pattern or the provider
    /// fails to serve it.
    /// </summary>
    internal static ElementState BuildState(ElementMatch match)
    {
        AutomationElement element = match.Element;
        ElementCandidate candidate = match.Candidate;
        System.Drawing.Rectangle rect = SafeUiaProperties.GetBoundingRectangle(element);

        return new ElementState(
            AutomationId: candidate.AutomationId,
            Name: SafeUiaProperties.GetName(element),
            ControlType: candidate.ControlType,
            ClassName: candidate.ClassName,
            WindowTitle: candidate.WindowTitle,
            IsEnabled: SafeUiaProperties.GetIsEnabled(element, fallback: false),
            IsVisible: !SafeUiaProperties.GetIsOffscreen(element, fallback: false),
            HasKeyboardFocus: SafeUiaProperties.GetHasKeyboardFocus(element),
            Value: SafeUiaProperties.GetIsPassword(element) ? null : SafeUiaProperties.GetValue(element),
            ToggleState: SafeUiaProperties.GetToggleState(element),
            IsSelected: SafeUiaProperties.GetIsSelected(element),
            SelectedItem: SafeRead(ReadSelectedItemName),
            X: rect.X,
            Y: rect.Y,
            Width: rect.Width,
            Height: rect.Height);

        string? ReadSelectedItemName()
        {
            AutomationElement[]? selection =
                element.Patterns.Selection.PatternOrDefault?.Selection.ValueOrDefault;
            return selection is { Length: > 0 }
                ? SafeUiaProperties.GetName(selection[0])
                : null;
        }
    }

    private static T? SafeRead<T>(Func<T?> read) => SafeUiaProperties.Read(read, default);
}
