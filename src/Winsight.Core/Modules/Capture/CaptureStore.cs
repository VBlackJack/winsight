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

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Modules.Capture;

/// <summary>What the capture store needs to know about a window, now.</summary>
public sealed record CaptureWindowState(
    int ProcessId,
    DateTime? ProcessStartTimeUtc,
    WindowBounds Bounds,
    string Title);

public interface ICaptureWindowProbe
{
    /// <summary>Null when the handle no longer names a window.</summary>
    CaptureWindowState? Read(long handle);
}

/// <summary>A point of a captured image, translated to its window.</summary>
public sealed record CapturedPoint(int X, int Y, WindowIdentity Window);

/// <summary>
/// Remembers how the latest scaled or cropped captures map to their windows, so
/// a pixel read on such an image is never taken for a window coordinate. Holds
/// metadata only, never pixels.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CaptureStore
{
    public const int Capacity = 64;
    public const string StaleCode = "capture_stale";
    public const string UnknownCode = "capture_unknown";

    private const string Hint =
        "Pixels of this image are not window coordinates: pass captureId with x and y to click_point, " +
        "hover_point or scroll_point.";
    private const string ClosedReason = "window_closed";
    private const string ProcessReason = "process_changed";
    private const string SizeReason = "window_resized";
    private const string TitleReason = "window_title";

    private readonly ICaptureWindowProbe _probe;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public CaptureStore()
        : this(new Win32CaptureWindowProbe())
    {
    }

    internal CaptureStore(ICaptureWindowProbe probe) => _probe = probe;

    /// <summary>
    /// Give a scaled or cropped capture an id and say why it is needed; a
    /// full-size capture is returned as it is.
    /// </summary>
    public static ScreenshotResult Remember(ScreenshotResult capture, CaptureStore? captures)
    {
        ArgumentNullException.ThrowIfNull(capture);
        return capture.Region is null || captures is null
            ? capture
            : capture with { CaptureId = captures.Add(capture), Hint = Hint };
    }

    /// <summary>
    /// The captureId rule of every point input: with an id, x and y are pixels
    /// of that capture, translated here, and the input is pinned to the captured
    /// window. Without one, nothing changes. Returns the refusal, or null.
    /// </summary>
    public static OperationResult? Apply(
        string? captureId, CaptureStore? captures, int processId, bool windowRelative, string? windowTitle,
        ref int x, ref int y, out WindowIdentity? capturedWindow)
    {
        capturedWindow = null;
        if (captureId is null)
        {
            return null;
        }
        if (!windowRelative)
        {
            return OperationResult.FailureWith(
                "captureId gives image pixels: it cannot be combined with coordinateSpace=screen. Nothing was sent.",
                new { code = FailureClassifier.InvalidArgumentsCode });
        }
        // A host always registers the store; without one no id can be known.
        if (captures is null)
        {
            return Unknown(captureId);
        }
        if (!captures.TryResolvePoint(
                captureId, processId, x, y, windowTitle, out CapturedPoint point, out OperationResult? refusal))
        {
            return refusal;
        }
        (x, y, capturedWindow) = (point.X, point.Y, point.Window);
        return null;
    }

    /// <summary>Remember a scaled or cropped capture and return its id; the oldest one is dropped when full.</summary>
    public string Add(ScreenshotResult capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        WindowIdentity window = capture.Window
            ?? throw new ArgumentException("The capture names no window.", nameof(capture));
        WindowRegion region = capture.Region
            ?? throw new ArgumentException("The capture names no region.", nameof(capture));

        CaptureWindowState? state = _probe.Read(window.Handle);
        Entry entry = new(window, state?.ProcessStartTimeUtc, region, capture.Width, capture.Height);
        string id = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            _entries[id] = entry;
            _order.Enqueue(id);
            while (_order.Count > Capacity)
            {
                _entries.Remove(_order.Dequeue());
            }
        }
        return id;
    }

    /// <summary>
    /// Translate image pixel (x, y) of a remembered capture. Refused when the id
    /// is not remembered, the pixel is outside the image, or the capture no
    /// longer describes the target. A window that only moved is accepted.
    /// </summary>
    public bool TryResolvePoint(
        string captureId,
        int processId,
        int x,
        int y,
        string? windowTitle,
        out CapturedPoint point,
        out OperationResult? refusal)
    {
        ArgumentNullException.ThrowIfNull(captureId);
        point = null!;
        Entry? entry;
        lock (_gate)
        {
            _entries.TryGetValue(captureId, out entry);
        }
        if (entry is null)
        {
            refusal = Unknown(captureId);
            return false;
        }
        if (!WindowPointMapper.Contains(entry.ImageWidth, entry.ImageHeight, x, y))
        {
            refusal = WindowGeometry.OutOfBounds(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Image pixel ({x}, {y}) is outside the captured image {entry.ImageWidth}x{entry.ImageHeight}."),
                new WindowBounds(0, 0, entry.ImageWidth, entry.ImageHeight));
            return false;
        }

        CaptureWindowState? state = _probe.Read(entry.Window.Handle);
        string? reason = StaleReason(entry, state, processId, windowTitle);
        if (reason is not null)
        {
            refusal = OperationResult.FailureWith(
                $"{StaleCode}: the capture no longer describes the target ({reason}). Capture again. " +
                "Nothing was sent.",
                new { code = StaleCode, captureId, reason });
            return false;
        }

        (int windowX, int windowY) = CaptureImage.ToWindowPoint(
            entry.Region, entry.ImageWidth, entry.ImageHeight, x, y);
        point = new CapturedPoint(windowX, windowY, entry.Window with { Bounds = state!.Bounds });
        refusal = null;
        return true;
    }

    private static OperationResult Unknown(string captureId) =>
        OperationResult.FailureWith(
            $"{UnknownCode}: captureId is unknown or expired. Capture again. Nothing was sent.",
            new { code = UnknownCode, captureId });

    private static string? StaleReason(Entry entry, CaptureWindowState? state, int processId, string? windowTitle)
    {
        if (state is null)
        {
            return ClosedReason;
        }
        if (processId != entry.Window.ProcessId || state.ProcessId != entry.Window.ProcessId ||
            state.ProcessStartTimeUtc != entry.ProcessStartTimeUtc)
        {
            return ProcessReason;
        }
        if (state.Bounds.Width != entry.Window.Bounds.Width || state.Bounds.Height != entry.Window.Bounds.Height)
        {
            return SizeReason;
        }
        return string.IsNullOrWhiteSpace(windowTitle) ||
               state.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase)
            ? null
            : TitleReason;
    }

    private sealed record Entry(
        WindowIdentity Window,
        DateTime? ProcessStartTimeUtc,
        WindowRegion Region,
        int ImageWidth,
        int ImageHeight);

    private sealed class Win32CaptureWindowProbe : ICaptureWindowProbe
    {
        private const int MaxTitleLength = 512;

        public CaptureWindowState? Read(long handle)
        {
            IntPtr hwnd = new(handle);
            if (GetWindowThreadProcessId(hwnd, out uint processId) == 0 || !GetWindowRect(hwnd, out Rect rect))
            {
                return null;
            }
            char[] title = new char[MaxTitleLength];
            int length = GetWindowText(hwnd, title, title.Length);
            return new CaptureWindowState(
                (int)processId,
                ReadStartTime((int)processId),
                new WindowBounds(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top),
                new string(title, 0, length));
        }

        // Unreadable for some protected processes; the handle and size checks remain.
        private static DateTime? ReadStartTime(int processId)
        {
            try
            {
                using Process process = Process.GetProcessById(processId);
                return process.StartTime.ToUniversalTime();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return null;
            }
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hwnd, [Out] char[] text, int maxCount);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }
    }
}
