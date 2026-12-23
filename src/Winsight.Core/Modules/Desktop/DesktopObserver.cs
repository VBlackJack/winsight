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
using System.Drawing.Imaging;
using System.Runtime.Versioning;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;

namespace Winsight.Core.Modules.Desktop;

/// <summary>Reads the monitors and windows of the desktop and pictures one monitor in memory.</summary>
[SupportedOSPlatform("windows")]
public sealed class DesktopObserver
{
    private const int ScreenCopyAttempts = 2;

    // No alpha: GDI writes never set it.
    private const PixelFormat CanvasPixelFormat = PixelFormat.Format24bppRgb;

    private readonly IDesktopReader _reader;
    private readonly IDesktopPainter _painter;

    public DesktopObserver()
        : this(new Win32DesktopReader(), new Win32DesktopPainter())
    {
    }

    internal DesktopObserver(IDesktopReader reader, IDesktopPainter painter)
    {
        _reader = reader;
        _painter = painter;
    }

    /// <summary>The monitors, primary first then left to right, top to bottom.</summary>
    public IReadOnlyList<MonitorReading> ReadMonitors() => DesktopLayout.Order(_reader.ReadMonitors());

    /// <summary>The visible top-level windows, topmost first.</summary>
    public IReadOnlyList<WindowReading> ReadWindows() => _reader.ReadWindows();

    /// <summary>
    /// Picture one monitor. Null when a screen copy was asked for and the windows kept
    /// changing while it was taken, so its pixels cannot be attributed to any window.
    /// </summary>
    public DesktopImage? Capture(MonitorReading monitor, DesktopImageRequest request)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(request);
        using Bitmap canvas = new(monitor.Bounds.Width, monitor.Bounds.Height, CanvasPixelFormat);
        IReadOnlyList<WindowReading> windows;
        WindowPicture[] pictures;
        if (request.Mode == DesktopImageMode.Screen)
        {
            if (CopyStableScreen(canvas, monitor.Bounds) is not { } copied)
            {
                return null;
            }
            (windows, pictures) = (copied, new WindowPicture[copied.Count]);
        }
        else
        {
            windows = ReadOnScreen(monitor.Bounds);
            pictures = DesktopComposer.Compose(
                canvas, monitor.Bounds, windows, window => MayDraw(window, request), _painter);
        }
        return Encode(canvas, monitor.Bounds, windows, pictures, request);
    }

    private static bool MayDraw(WindowReading window, DesktopImageRequest request)
    {
        // An unreadable owner cannot be checked against any policy.
        if (window.ProcessId <= 0)
        {
            return false;
        }
        return request.Mode switch
        {
            DesktopImageMode.TargetOnly =>
                (request.IsTarget?.Invoke(window) ?? window.ProcessId == request.TargetProcessId) &&
                request.MayRead(window.ProcessId),
            DesktopImageMode.Permitted =>
                window.ProcessName.Length > 0 && request.MayRead(window.ProcessId),
            _ => false,
        };
    }

    private List<WindowReading> ReadOnScreen(WindowBounds monitor) =>
        _reader.ReadWindows()
            .Where(window => DesktopLayout.IsOnScreen(window) && DesktopLayout.Intersects(window, monitor))
            .ToList();

    private List<WindowReading>? CopyStableScreen(Bitmap canvas, WindowBounds monitor)
    {
        for (int attempt = 0; attempt < ScreenCopyAttempts; attempt++)
        {
            List<WindowReading> before = ReadOnScreen(monitor);
            _painter.CopyScreen(monitor, canvas);
            List<WindowReading> after = ReadOnScreen(monitor);
            if (Placement(before).SequenceEqual(Placement(after)))
            {
                return after;
            }
        }
        return null;
    }

    private static IEnumerable<(long Handle, WindowBounds Bounds)> Placement(IReadOnlyList<WindowReading> windows) =>
        windows.Select(window => (window.Handle, window.Bounds));

    private static DesktopImage Encode(
        Bitmap canvas,
        WindowBounds monitor,
        IReadOnlyList<WindowReading> windows,
        WindowPicture[] pictures,
        DesktopImageRequest request)
    {
        WindowRegion whole = new(0, 0, canvas.Width, canvas.Height);
        using Bitmap image = CaptureImage.Render(
            canvas, whole, DesktopImageSizing.Scale(canvas.Width, canvas.Height, request.Scale));
        using MemoryStream png = new();
        PngEncoder.Save(image, png);
        List<CapturedWindow> drawn = windows
            .Select((window, index) => new CapturedWindow(
                new WindowIdentity(window.ProcessId, window.Handle, window.Bounds),
                DesktopLayout.VisibleArea(window),
                pictures[index] != WindowPicture.Drawn,
                pictures[index] == WindowPicture.Masked,
                pictures[index] == WindowPicture.Stretched))
            .ToList();
        return new DesktopImage(
            png.ToArray(),
            request.Mode == DesktopImageMode.Screen ? DesktopImage.ScreenSource : DesktopImage.ComposedSource,
            pictures.Count(picture => picture != WindowPicture.Drawn),
            new MonitorCapture(monitor, image.Width, image.Height, drawn),
            pictures.Count(picture => picture == WindowPicture.Stretched));
    }
}
