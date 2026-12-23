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
using Winsight.Core.Models;

namespace Winsight.Mcp.Tools;

/// <summary>The data of a refused step: why its target could not be resolved.</summary>
internal sealed record StepRefusalData(string Code, string? TruncationReason = null);

/// <summary>The observation a step acts in, and the elements in it that match its target.</summary>
internal sealed record StepResolution(SceneStore.Entry Scene, IReadOnlyList<SceneElement> Matches)
{
    public const string AmbiguousCode = "step_target_ambiguous";
    public const string IncompleteCode = "scene_incomplete";
    public const string NotFoundCode = "step_target_not_found";

    /// <summary>Why no single element can be acted on, else null. Two matches stay two, truncated or not.</summary>
    public StepRefusalData? Refusal => Matches.Count > 1
        ? new StepRefusalData(AmbiguousCode)
        : Scene.Capture.Truncated
            ? new StepRefusalData(IncompleteCode, Scene.Capture.TruncationReason)
            : Matches.Count == 0 ? new StepRefusalData(NotFoundCode) : null;

    /// <summary>
    /// Searches the whole window for the target, not only the first page of the
    /// scene. any_change keeps the usual capture: it compares against the whole scene.
    /// </summary>
    public static StepResolution Resolve(
        SceneStore store, int processId, ElementLocator target, string? windowTitle, string expectationKind)
    {
        if (expectationKind == ExpectationKinds.AnyChange)
        {
            SceneStore.Entry page = VerifiedSceneTool.Capture(store, processId, windowTitle);
            return new StepResolution(page, page.Capture.Elements.Where(e => VerifiedSceneTool.Matches(e, target)).ToArray());
        }
        using Process process = Process.GetProcessById(processId);
        long started = process.StartTime.ToUniversalTime().Ticks;
        SceneCapture matching = store.Services.Driver.CaptureMatching(processId, windowTitle, target);
        return new StepResolution(store.Add(processId, started, windowTitle, matching, latest: false), matching.Elements);
    }
}
