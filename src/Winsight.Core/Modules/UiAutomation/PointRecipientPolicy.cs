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
    /// True when input aimed at an element reaches it. The root window under the
    /// point is the one that hosts the element (the matched window of the search
    /// when the host is unknown). A window merely linked to it by the owner chain
    /// can be a popup UI Automation lists under the element's window, or a
    /// drop-down, menu or dialog covering the element: only what UI Automation
    /// reports at the point tells them apart. Every other window is occlusion.
    /// </summary>
    /// <param name="recipientRoot">Root window under the point.</param>
    /// <param name="hostRoot">Root window that really hosts the element; 0 when unknown.</param>
    /// <param name="matchedWindow">Root of the window the search matched; 0 when unknown.</param>
    /// <param name="ownerOf">Owner of a window, 0 when it has none.</param>
    /// <param name="pointIsElement">Whether the element at the point is the target or inside it; asked only when needed.</param>
    public static bool AcceptsForElement(
        long recipientRoot, long hostRoot, long matchedWindow, Func<long, long> ownerOf, Func<bool> pointIsElement)
    {
        ArgumentNullException.ThrowIfNull(ownerOf);
        ArgumentNullException.ThrowIfNull(pointIsElement);
        if (recipientRoot == 0)
        {
            return false;
        }
        if (recipientRoot == (hostRoot != 0 ? hostRoot : matchedWindow))
        {
            return true;
        }
        return IsOwnerLinked(recipientRoot, hostRoot, matchedWindow, ownerOf) && pointIsElement();
    }

    /// <summary>True when the window is one of the two, or linked to one by the owner chain.</summary>
    public static bool IsOwnerLinked(long window, long hostRoot, long matchedWindow, Func<long, long> ownerOf) =>
        IsLinked(window, hostRoot, ownerOf) || IsLinked(window, matchedWindow, ownerOf);

    /// <summary>
    /// True when keys sent while <paramref name="foregroundRoot"/> is in front
    /// reach an element of <paramref name="elementRoot"/>: that window itself, or
    /// its owner staying in front of a non-activating popup. A window the element's
    /// window owns, such as a dialog opened while typing, is not the target.
    /// </summary>
    public static bool ForegroundTakesKeys(long foregroundRoot, long elementRoot, Func<long, long> ownerOf)
    {
        ArgumentNullException.ThrowIfNull(ownerOf);
        return foregroundRoot != 0 && elementRoot != 0 &&
            (foregroundRoot == elementRoot || IsOwnedBy(elementRoot, foregroundRoot, ownerOf));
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
