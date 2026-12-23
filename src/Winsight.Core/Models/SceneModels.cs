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

using System.Text.Json.Serialization;
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Models;

/// <summary>A short-lived, observation-scoped target with explicit provenance.</summary>
public sealed record SceneElement(
    string Ref, string Source, string Role, string Name, string? Value,
    bool Enabled, bool Visible, bool Focused, bool? Selected,
    WindowBounds Bounds, IReadOnlyList<string> Actions,
    [property: JsonIgnore] WindowIdentity Window,
    ElementLocator Locator,
    [property: JsonIgnore] string Identity,
    [property: JsonIgnore] string? BackendId = null,
    double? Confidence = null,
    string? ToggleState = null,
    [property: JsonIgnore] string? StateHash = null,
    string? ExpandCollapseState = null,
    [property: JsonIgnore] string? ParentIdentity = null,
    // The full length of a text that was cut; absent when it is complete.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? NameLength = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ValueLength = null)
{
    /// <summary>Owning window handle, serialized instead of the full window identity (bounds live in windows[]). Null for handle 0 (DOM).</summary>
    public long? WindowHandle => Window.Handle == 0 ? null : Window.Handle;
}

/// <summary>Expectation is evaluated against the same authorized process as the action.</summary>
public sealed record SceneExpectation(
    string Kind, string? Expected = null, ElementLocator? Locator = null,
    string? WindowTitle = null, string? TypeName = null, string? FieldName = null,
    string? CssSelector = null);

/// <summary>No implicit retry is permitted after dispatch.</summary>
public sealed record SceneAction(
    string Observation, string Target, string Action, SceneExpectation Expect,
    string? Text = null, string? ItemName = null, string? Destination = null,
    string[]? Targets = null, int TimeoutMs = 3000, bool DryRun = false,
    bool Recover = true, bool ObserveAfter = false, bool BackgroundOnly = false);

/// <summary>Dispatched is distinct from Verified, including on exceptions or cancellation.</summary>
public sealed record VerifiedActionResult(
    string Status, bool Dispatched, bool Verified, string Message,
    string? Observation = null, object? Evidence = null, object? Recovery = null,
    object? NextObservation = null, object? Diff = null, object? Hint = null, object? Data = null);

public sealed record SceneCapture(
    IReadOnlyList<WindowDescriptor> Windows, IReadOnlyList<SceneElement> Elements,
    bool Truncated, string Source, string? DocumentIdentity = null,
    string? SurfaceHint = null, IReadOnlyList<string>? MatchingProfiles = null,
    string? IntegrityWarning = null, string? TruncationReason = null)
{
    private readonly SceneGaps _gaps;

    /// <summary>
    /// Everything that left elements out. <see cref="TruncationReason"/> names one
    /// cause only, and a comparison of two captures needs all of them.
    /// </summary>
    [JsonIgnore]
    public SceneGaps Gaps
    {
        get => _gaps | SceneGapReasons.Of(TruncationReason);
        init => _gaps = value;
    }
}

/// <summary>Why a capture does not hold every element.</summary>
[Flags]
public enum SceneGaps
{
    None = 0,
    /// <summary>A branch or a window could not be read.</summary>
    FailedReads = 1,
    /// <summary>The walk stopped on its time budget or its node limit.</summary>
    Stopped = 2,
    /// <summary>More elements matched than were asked for.</summary>
    Capped = 4,
}

/// <summary>Filter parameters used to produce a <see cref="SceneCapture"/>.</summary>
public sealed record SceneCaptureFilter(
    string? WindowTitle = null,
    int MaxResults = 200,
    bool ActionableOnly = false,
    string? FilterText = null,
    bool IncludeOcr = false,
    // How the observation is written; it follows into recovery and observeAfter.
    bool Compact = false)
{
    public bool HasElementFilter => ActionableOnly || !string.IsNullOrWhiteSpace(FilterText);
}
