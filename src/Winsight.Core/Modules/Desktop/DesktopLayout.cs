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

using System.Runtime.Versioning;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;

namespace Winsight.Core.Modules.Desktop;

/// <summary>Pure rules over monitor and window rectangles.</summary>
[SupportedOSPlatform("windows")]
public static class DesktopLayout
{
    public const string NormalState = "normal";
    public const string MinimizedState = "minimized";
    public const string MaximizedState = "maximized";

    /// <summary>The primary monitor first, then left to right, top to bottom.</summary>
    public static IReadOnlyList<MonitorReading> Order(IEnumerable<MonitorReading> monitors) =>
        monitors
            .OrderByDescending(monitor => monitor.Primary)
            .ThenBy(monitor => monitor.Bounds.Left)
            .ThenBy(monitor => monitor.Bounds.Top)
            .ToList();

    /// <summary>Whether the inventory names the window.</summary>
    public static bool IsListed(WindowReading window) =>
        !window.IsCloaked && !window.IsToolWindow && HasSize(window.Bounds);

    /// <summary>Whether the window puts pixels on the screen that a click can land on.</summary>
    public static bool IsOnScreen(WindowReading window) =>
        !window.IsMinimized && !window.IsCloaked && !window.IsZeroAlpha && !window.IsClickThrough &&
        HasSize(window.Bounds);

    /// <summary>The part of the window that is seen: the DWM frame, else the whole window rectangle.</summary>
    public static WindowBounds VisibleArea(WindowReading window)
    {
        ScreenBlitRect area = ScreenBlitGeometry.ComputeBlitRect(window.Bounds, window.Frame);
        return new WindowBounds(area.SourceLeft, area.SourceTop, area.Width, area.Height);
    }

    public static string State(WindowReading window) =>
        window.IsMinimized ? MinimizedState : window.IsMaximized ? MaximizedState : NormalState;

    /// <summary>
    /// The 1-based index of the monitor holding the largest part of the window;
    /// null when it is minimized or on no monitor.
    /// </summary>
    public static int? MonitorOf(WindowReading window, IReadOnlyList<MonitorReading> ordered)
    {
        if (window.IsMinimized)
        {
            return null;
        }
        WindowBounds area = VisibleArea(window);
        int? best = null;
        long bestOverlap = 0;
        for (int index = 0; index < ordered.Count; index++)
        {
            long overlap = Overlap(area, ordered[index].Bounds);
            if (overlap > bestOverlap)
            {
                (best, bestOverlap) = (index + 1, overlap);
            }
        }
        return best;
    }

    /// <summary>
    /// Whether one window above <paramref name="index"/> covers the whole visible area
    /// of that window. A cover made of several windows is not detected.
    /// </summary>
    public static bool IsOccluded(IReadOnlyList<WindowReading> topmostFirst, int index)
    {
        WindowReading window = topmostFirst[index];
        if (window.IsMinimized)
        {
            return false;
        }
        WindowBounds area = VisibleArea(window);
        return topmostFirst.Take(index).Any(above => IsOnScreen(above) && Covers(VisibleArea(above), area));
    }

    public static bool Intersects(WindowReading window, WindowBounds monitor) =>
        Overlap(VisibleArea(window), monitor) > 0;

    private static bool HasSize(WindowBounds bounds) => bounds.Width > 0 && bounds.Height > 0;

    private static bool Covers(WindowBounds outer, WindowBounds inner) =>
        outer.Left <= inner.Left && outer.Top <= inner.Top &&
        outer.Left + outer.Width >= inner.Left + inner.Width &&
        outer.Top + outer.Height >= inner.Top + inner.Height;

    private static long Overlap(WindowBounds a, WindowBounds b)
    {
        long width = Math.Min(a.Left + a.Width, b.Left + b.Width) - Math.Max(a.Left, b.Left);
        long height = Math.Min(a.Top + a.Height, b.Top + b.Height) - Math.Max(a.Top, b.Top);
        return width > 0 && height > 0 ? width * height : 0;
    }
}
