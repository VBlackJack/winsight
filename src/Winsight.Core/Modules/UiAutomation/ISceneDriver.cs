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

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Seam over live scene capture and action dispatch so tools can run against a fake driver in tests.
/// </summary>
public interface ISceneDriver
{
    SceneCapture Capture(
        int processId,
        string? title,
        int maximum,
        TimeSpan? timeBudget = null,
        TimeProvider? timeProvider = null);

    OperationResult Act(SceneElement node, SceneAction action, IReadOnlyList<SceneElement> additional, Action beforeDispatch);

    /// <summary>
    /// Every element matching the locator, searched up to the traversal limit
    /// instead of one page; the locator index is ignored. This default filters a
    /// capture, so it cannot match a class name or a descendant text.
    /// </summary>
    SceneCapture CaptureMatching(int processId, string? title, ElementLocator target, TimeSpan? timeBudget = null)
    {
        SceneCapture all = Capture(processId, title, UiaDefaults.MaxTraversalNodes, timeBudget);
        return all with
        {
            Elements = all.Elements
                .Where(e => LocatorMatcher.Matches(
                    target, e.Locator.AutomationId, e.Locator.Name ?? e.Name, className: null, e.Role))
                .ToList(),
        };
    }

    /// <summary>
    /// The current state of an observed element, found again by its identity in
    /// its window, with its text uncut. Null when it is gone or the driver cannot tell.
    /// Throws <see cref="Diagnostics.TargetNotRespondingException"/> when its window
    /// does not answer, so that silence is not taken for an element that left.
    /// </summary>
    ElementState? ReadPinned(int processId, SceneElement element) => null;
}
