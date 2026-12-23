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
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.Versioning;
using Winsight.Core.Models;

namespace Winsight.Core.Modules.Desktop;

/// <summary>
/// Builds a monitor picture from the windows themselves, so a window that may not
/// be shown never has its pixels read.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class DesktopComposer
{
    private const int FlatBorderWidth = 2;

    internal static readonly Color BackgroundColor = Color.FromArgb(32, 32, 32);
    internal static readonly Color FlatFillColor = Color.FromArgb(96, 96, 96);
    internal static readonly Color FlatBorderColor = Color.FromArgb(192, 192, 192);

    // No alpha: GDI writes may leave it at zero, which would draw the window as nothing.
    private const PixelFormat WindowPixelFormat = PixelFormat.Format32bppRgb;

    /// <summary>
    /// Draw the windows bottom to top. Returns, in the order given, whether each one
    /// ended as a flat rectangle.
    /// </summary>
    public static bool[] Compose(
        Bitmap canvas,
        WindowBounds monitor,
        IReadOnlyList<WindowReading> topmostFirst,
        Func<WindowReading, bool> mayDraw,
        IDesktopPainter painter)
    {
        bool[] flat = new bool[topmostFirst.Count];
        using Graphics graphics = Graphics.FromImage(canvas);
        graphics.Clear(BackgroundColor);
        for (int index = topmostFirst.Count - 1; index >= 0; index--)
        {
            WindowReading window = topmostFirst[index];
            WindowBounds area = DesktopLayout.VisibleArea(window);
            Rectangle target = new(area.Left - monitor.Left, area.Top - monitor.Top, area.Width, area.Height);
            flat[index] = !mayDraw(window) || window.IsHung || !TryDraw(graphics, window, area, target, painter);
            if (flat[index])
            {
                DrawFlat(graphics, target);
            }
        }
        return flat;
    }

    private static bool TryDraw(
        Graphics graphics, WindowReading window, WindowBounds area, Rectangle target, IDesktopPainter painter)
    {
        using Bitmap printed = new(window.Bounds.Width, window.Bounds.Height, WindowPixelFormat);
        if (!painter.TryPrintWindow(window.Handle, printed))
        {
            return false;
        }
        Rectangle source = new(
            area.Left - window.Bounds.Left, area.Top - window.Bounds.Top, area.Width, area.Height);
        graphics.DrawImage(printed, target, source, GraphicsUnit.Pixel);
        return true;
    }

    private static void DrawFlat(Graphics graphics, Rectangle area)
    {
        using SolidBrush fill = new(FlatFillColor);
        using Pen border = new(FlatBorderColor, FlatBorderWidth) { Alignment = PenAlignment.Inset };
        graphics.FillRectangle(fill, area);
        graphics.DrawRectangle(border, area);
    }
}
