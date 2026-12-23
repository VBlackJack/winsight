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

/// <summary>How an action reaches its window before it acts.</summary>
internal enum WindowApproach
{
    /// <summary>A pattern call only: neither the focus nor the pointer moves.</summary>
    None,
    /// <summary>The keyboard focus is given to the target first.</summary>
    Focus,
    /// <summary>The pointer is moved on the window.</summary>
    Pointer,
}

/// <summary>
/// The raised-window check of a scene action. Either approach can bring a minimized
/// window forward, so the check is asked before the input or the pattern.
/// </summary>
internal static class RaisedGate
{
    private const string FocusMovedNote = " The keyboard focus had already moved to the target; nothing else was sent.";

    public static WindowApproach ApproachOf(string action, bool backgroundOnly, bool usesPointer)
    {
        if (backgroundOnly) return WindowApproach.None;
        if (usesPointer) return WindowApproach.Pointer;
        return action == "scroll_into_view" ? WindowApproach.None : WindowApproach.Focus;
    }

    /// <summary>
    /// Takes the focus when the action does, asks the check for each window, then marks
    /// the dispatch. A refusal is returned before <paramref name="beforeDispatch"/> runs,
    /// and says so when the focus had moved.
    /// </summary>
    public static OperationResult? Open(
        RaisedWindowCheck? check,
        WindowApproach approach,
        IReadOnlyList<WindowIdentity> windows,
        Action takeFocus,
        Action beforeDispatch)
    {
        if (check is not null && approach != WindowApproach.None)
        {
            if (approach == WindowApproach.Focus) takeFocus();
            foreach (WindowIdentity window in windows.DistinctBy(w => w.Handle))
            {
                if (check(window.ProcessId, window.Handle) is not { } refused) continue;
                return approach == WindowApproach.Focus
                    ? refused with { Error = refused.Error + FocusMovedNote }
                    : refused;
            }
        }
        beforeDispatch();
        return null;
    }
}
