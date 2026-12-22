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

using System.Drawing;
using System.Globalization;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Winsight.Core.Models;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>What must hold before a physical click is aimed at an element.</summary>
internal static class ElementPointer
{
    internal const string NoBoundsCode = "element_has_no_bounds";
    internal const string OffDesktopCode = "point_off_desktop";

    private const int MaxAncestorDepth = 64;
    private const string OcclusionAdvice =
        "Close the covering window or raise the target (click_point with focusWindow=true raises it), then retry.";

    /// <summary>Root of the window that really hosts the element: that of its nearest ancestor with a handle.</summary>
    internal static long HostRoot(UIA3Automation automation, AutomationElement element)
    {
        ITreeWalker walker = automation.TreeWalkerFactory.GetRawViewWalker();
        AutomationElement? current = element;
        for (int depth = 0; current is not null && depth < MaxAncestorDepth; depth++)
        {
            IntPtr handle = SafeUiaProperties.GetNativeWindowHandle(current);
            if (handle != IntPtr.Zero)
            {
                return WindowGeometry.RootOf(handle.ToInt64());
            }
            AutomationElement child = current;
            current = SafeUiaProperties.Read<AutomationElement?>(() => walker.GetParent(child));
        }
        return 0;
    }

    /// <summary>
    /// Whether UI Automation's element at <paramref name="point"/> is
    /// <paramref name="target"/> or one of its descendants.
    /// </summary>
    internal static bool PointReaches(UIA3Automation automation, AutomationElement target, Point point)
    {
        int[] wanted = SafeUiaProperties.GetRuntimeId(target);
        if (wanted.Length == 0)
        {
            return false;
        }
        ITreeWalker walker = automation.TreeWalkerFactory.GetRawViewWalker();
        AutomationElement? current = SafeUiaProperties.Read<AutomationElement?>(() => automation.FromPoint(point));
        for (int depth = 0; current is not null && depth < MaxAncestorDepth; depth++)
        {
            if (SafeUiaProperties.GetRuntimeId(current).AsSpan().SequenceEqual(wanted))
            {
                return true;
            }
            AutomationElement child = current;
            current = SafeUiaProperties.Read<AutomationElement?>(() => walker.GetParent(child));
        }
        return false;
    }

    /// <summary>
    /// Null when a click at <paramref name="point"/> reaches the element with
    /// these bounds, else why it must not be sent.
    /// </summary>
    internal static OperationResult? Refusal(
        int boundsWidth, int boundsHeight, Point point, long hostRoot, long matchedWindow,
        Func<bool> pointIsElement, string context = "")
    {
        if (boundsWidth <= 0 || boundsHeight <= 0)
        {
            return Refuse(NoBoundsCode, context + "the element has empty bounds, so there is no point to click.");
        }
        if (!PointRecipientPolicy.IsOnDesktop(point.X, point.Y, VirtualDesktopCoordinates.QueryCurrent()))
        {
            return Refuse(OffDesktopCode, string.Create(
                CultureInfo.InvariantCulture,
                $"{context}the element's point ({point.X}, {point.Y}) lies outside the virtual desktop."));
        }
        return WindowGeometry.CheckElementRecipient(
            hostRoot, matchedWindow, point.X, point.Y, OcclusionAdvice, pointIsElement, context);
    }

    private static OperationResult Refuse(string code, string detail) =>
        OperationResult.FailureWith($"{code}: {detail}", new { code });
}
