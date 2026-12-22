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
/// Win32 facts about the window that would receive physical input at a point
/// (<c>WindowFromPoint</c>) and its root ancestor (<c>GetAncestor(GA_ROOT)</c>).
/// A zero handle or process id means the fact could not be read.
/// </summary>
/// <param name="Recipient">Window under the point.</param>
/// <param name="RecipientProcessId">Process that owns the window under the point.</param>
/// <param name="Root">Top-level window the recipient is parented into.</param>
/// <param name="RootProcessId">Process that owns that top-level window.</param>
public readonly record struct PointRecipient(long Recipient, uint RecipientProcessId, long Root, uint RootProcessId);

/// <summary>
/// Decides whether physical input at a point reaches the intended target.
/// The recipient is accepted when the target process owns it, or when it is a
/// child window of another process (a WebView2 <c>Chrome_WidgetWin_1</c> surface
/// owned by msedgewebview2.exe) parented into a top-level window of the target
/// process. Any other top-level window or process on top of the point is
/// occlusion and is refused.
/// </summary>
public static class PointRecipientPolicy
{
    private const int MaxOwnerChainDepth = 16;

    /// <summary>True when input at the point reaches the target process and window.</summary>
    /// <param name="recipient">Facts about the window under the point.</param>
    /// <param name="targetProcessId">Process the input is meant for.</param>
    /// <param name="targetWindow">Top-level window the input is meant for.</param>
    /// <param name="allowOtherWindow">Accept any top-level window of the target process.</param>
    public static bool Accepts(PointRecipient recipient, int targetProcessId, long targetWindow, bool allowOtherWindow)
    {
        if (recipient.Recipient == 0 || recipient.RecipientProcessId == 0 || targetProcessId <= 0)
        {
            return false;
        }
        uint target = (uint)targetProcessId;
        bool inTargetWindow = recipient.Root != 0 && recipient.Root == targetWindow;
        if (recipient.RecipientProcessId == target)
        {
            return allowOtherWindow || inTargetWindow;
        }
        // A foreign-process recipient is only a hosted surface when its root is a target window.
        return recipient.Root != 0 && recipient.RootProcessId == target && (allowOtherWindow || inTargetWindow);
    }

    /// <summary>
    /// True when input aimed at an element reaches it: the root window under the
    /// point is the root that hosts the element or the matched window of the
    /// search, or is linked to one of them by the owner chain (a menu, popup or
    /// dialog of that window, or the window that owns it). Every other window,
    /// of the same process or not, is occlusion. A window reached only through
    /// the owner chain is also occlusion when the element's window is disabled:
    /// that is a modal dialog in front of it, not a menu or popup of it.
    /// </summary>
    /// <param name="recipientRoot">Root window under the point.</param>
    /// <param name="hostRoot">Root window that really hosts the element; 0 when unknown.</param>
    /// <param name="matchedWindow">Root of the window the search matched; 0 when unknown.</param>
    /// <param name="elementWindowEnabled">Whether the host root, or the matched window when it is unknown, is enabled.</param>
    /// <param name="ownerOf">Owner of a window, 0 when it has none.</param>
    public static bool AcceptsForElement(long recipientRoot, long hostRoot, long matchedWindow, bool elementWindowEnabled, Func<long, long> ownerOf)
    {
        ArgumentNullException.ThrowIfNull(ownerOf);
        if (recipientRoot == 0)
        {
            return false;
        }
        if (recipientRoot == hostRoot || recipientRoot == matchedWindow)
        {
            return true;
        }
        return elementWindowEnabled &&
            (IsLinked(recipientRoot, hostRoot, ownerOf) || IsLinked(recipientRoot, matchedWindow, ownerOf));
    }

    /// <summary>True when the screen point lies on the virtual desktop.</summary>
    public static bool IsOnDesktop(int x, int y, VirtualDesktopBounds desktop) =>
        x >= desktop.Left && y >= desktop.Top &&
        x < (long)desktop.Left + desktop.Width && y < (long)desktop.Top + desktop.Height;

    private static bool IsLinked(long window, long target, Func<long, long> ownerOf) =>
        target != 0 && (window == target || IsOwnedBy(window, target, ownerOf) || IsOwnedBy(target, window, ownerOf));

    private static bool IsOwnedBy(long window, long owner, Func<long, long> ownerOf)
    {
        long current = ownerOf(window);
        // Bounded: owner handles come from the system, and a cycle must not hang the call.
        for (int depth = 0; current != 0 && depth < MaxOwnerChainDepth; depth++)
        {
            if (current == owner)
            {
                return true;
            }
            current = ownerOf(current);
        }
        return false;
    }
}
