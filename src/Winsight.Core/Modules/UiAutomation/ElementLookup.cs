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

/// <summary>Why a strict single-element lookup ended.</summary>
public enum ElementLookupStatus
{
    Found,
    None,
    Ambiguous,
    IndexOutOfRange,
    WindowNotFound,
}

/// <summary>
/// A lookup with what it established. <see cref="Complete"/> is false when a
/// branch of the tree could not be read or a size limit was hit.
/// </summary>
public sealed record ElementProbe(OperationResult Result, ElementLookupStatus Status, bool Complete)
{
    /// <summary>True only when the walk saw everything and nothing matched.</summary>
    public bool ProvesAbsence =>
        Complete && Status is ElementLookupStatus.None or ElementLookupStatus.WindowNotFound;

    internal static ElementLookupStatus Classify(int windowCount, int matchCount, int? index)
    {
        if (windowCount == 0)
        {
            return ElementLookupStatus.WindowNotFound;
        }
        if (matchCount == 0)
        {
            return ElementLookupStatus.None;
        }
        if (index is int picked)
        {
            return picked >= 0 && picked < matchCount
                ? ElementLookupStatus.Found
                : ElementLookupStatus.IndexOutOfRange;
        }
        return matchCount > 1 ? ElementLookupStatus.Ambiguous : ElementLookupStatus.Found;
    }
}
