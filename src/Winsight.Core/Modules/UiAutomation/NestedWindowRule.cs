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

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Tells a window nested under another window's UI Automation root apart from
/// content of that window. A UWP CoreWindow or an MDI child is parented into its
/// frame; an owned dialog is its own root and is walked from there.
/// </summary>
internal static class NestedWindowRule
{
    /// <summary>True when the handle names another top-level window; <paramref name="rootOf"/> gives the root of a window.</summary>
    public static bool IsSeparateRoot(long handle, long rootHandle, Func<long, long> rootOf) =>
        handle != 0 && handle != rootHandle && rootOf(handle) == handle;
}
