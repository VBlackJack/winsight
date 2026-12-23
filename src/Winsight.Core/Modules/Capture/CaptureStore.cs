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
/// One window of a monitor picture: its identity at capture, the screen area it
/// took there, and whether only a flat rectangle stands for it. Masked tells a
/// window that may not be shown from one that gave no pixels, and Stretched one
/// that no picture of the monitor will ever compose.
/// </summary>
public sealed record CapturedWindow(
    WindowIdentity Window, WindowBounds Area, bool Flat, bool Masked = false, bool Stretched = false);

/// <summary>A monitor picture: the monitor, the image size and its windows, topmost first.</summary>
public sealed record MonitorCapture(
    WindowBounds Monitor, int ImageWidth, int ImageHeight, IReadOnlyList<CapturedWindow> Windows);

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
    public const string UnownedCode = "capture_point_unowned";

    private const string Hint =
        "Pixels of this image are not window coordinates: pass captureId with x and y to click_point, " +
        "hover_point or scroll_point.";

    /// <summary>The hint of a monitor picture, whose pixels belong to several windows.</summary>
    public const string MonitorHint =
        Hint + " processId (or the session target) must be the process owning the window under the pixel.";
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
        return Store(new WindowEntry(
            window, state?.ProcessStartTimeUtc, region, capture.Width, capture.Height));
    }

    /// <summary>Remember a monitor picture and return its id.</summary>
    public string AddMonitor(MonitorCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        List<MonitorWindow> windows = capture.Windows
            .Select(drawn => new MonitorWindow(
                drawn.Window,
                drawn.Flat ? null : _probe.Read(drawn.Window.Handle)?.ProcessStartTimeUtc,
                drawn.Area,
                drawn.Flat,
                drawn.Masked,
                drawn.Stretched))
            .ToList();
        return Store(new MonitorEntry(capture.Monitor, windows, capture.ImageWidth, capture.ImageHeight));
    }

    private string Store(Entry entry)
    {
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

        return entry is MonitorEntry monitor
            ? TryResolveOnMonitor(monitor, captureId, processId, x, y, windowTitle, out point, out refusal)
            : TryResolveOnWindow((WindowEntry)entry, captureId, processId, x, y, windowTitle, out point, out refusal);
    }

    private bool TryResolveOnWindow(
        WindowEntry entry, string captureId, int processId, int x, int y, string? windowTitle,
        out CapturedPoint point, out OperationResult? refusal)
    {
        point = null!;
        if (!TryCheckStale(
                captureId, entry.Window, entry.ProcessStartTimeUtc, processId, windowTitle,
                out WindowBounds current, out refusal))
        {
            return false;
        }
        (int windowX, int windowY) = CaptureImage.ToWindowPoint(
            entry.Region, entry.ImageWidth, entry.ImageHeight, x, y);
        point = new CapturedPoint(windowX, windowY, entry.Window with { Bounds = current });
        return true;
    }

    // The pixel belongs to the topmost window drawn over it; the point is relative
    // to that window as it was, so it follows a window that only moved.
    private bool TryResolveOnMonitor(
        MonitorEntry entry, string captureId, int processId, int x, int y, string? windowTitle,
        out CapturedPoint point, out OperationResult? refusal)
    {
        point = null!;
        WindowRegion monitor = new(
            entry.Monitor.Left, entry.Monitor.Top, entry.Monitor.Width, entry.Monitor.Height);
        (int screenX, int screenY) = CaptureImage.ToWindowPoint(
            monitor, entry.ImageWidth, entry.ImageHeight, x, y);
        MonitorWindow? owner = entry.Windows.FirstOrDefault(window => Contains(window.Area, screenX, screenY));
        if (owner is null || owner.Flat)
        {
            refusal = Unowned(captureId, owner, processId);
            return false;
        }
        // Said before the staleness checks: the capture is good, the call names the wrong process.
        if (owner.Window.ProcessId != processId)
        {
            refusal = OtherProcess(captureId, owner.Window.ProcessId, processId);
            return false;
        }
        if (!TryCheckStale(
                captureId, owner.Window, owner.ProcessStartTimeUtc, processId, windowTitle,
                out WindowBounds current, out refusal))
        {
            return false;
        }
        point = new CapturedPoint(
            screenX - owner.Window.Bounds.Left,
            screenY - owner.Window.Bounds.Top,
            owner.Window with { Bounds = current });
        return true;
    }

    private bool TryCheckStale(
        string captureId, WindowIdentity window, DateTime? startedAt, int processId, string? windowTitle,
        out WindowBounds current, out OperationResult? refusal)
    {
        CaptureWindowState? state = _probe.Read(window.Handle);
        string? reason = StaleReason(window, startedAt, state, processId, windowTitle);
        if (reason is not null)
        {
            current = null!;
            // Nothing is stale when the window passes every check for its own process.
            refusal = processId != window.ProcessId &&
                      StaleReason(window, startedAt, state, window.ProcessId, windowTitle) is null
                ? WrongProcess(captureId, window.ProcessId, processId)
                : OperationResult.FailureWith(
                    $"{StaleCode}: the capture no longer describes the target ({reason}). Capture again. " +
                    "Nothing was sent.",
                    new { code = StaleCode, captureId, reason });
            return false;
        }
        current = state!.Bounds;
        refusal = null;
        return true;
    }

    private static bool Contains(WindowBounds area, int screenX, int screenY) =>
        WindowPointMapper.Contains(area.Width, area.Height, screenX - area.Left, screenY - area.Top);

    private static OperationResult Unowned(string captureId, MonitorWindow? owner, int processId)
    {
        int? ownerProcessId = owner?.Window.ProcessId;
        if (owner is { Masked: false })
        {
            return NoPixels(captureId, owner.Window.ProcessId, processId, owner.Stretched);
        }
        string what = ownerProcessId is int masked
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"the pixel is on a masked window of process {masked}. set_target that window's process")
            : "no window of the image is under the pixel. set_target the process of the window to act on";
        return OperationResult.FailureWith(
            $"{UnownedCode}: {what} and call observe_desktop again. Nothing was sent.",
            new { code = UnownedCode, captureId, processId = ownerProcessId });
    }

    // The window may be shown: targeting it again would not make it drawable.
    private static OperationResult NoPixels(string captureId, int owner, int processId, bool stretched)
    {
        string screen = owner == processId
            ? "use"
            : string.Create(CultureInfo.InvariantCulture, $"set_target process {owner} and use");
        if (stretched)
        {
            return OperationResult.FailureWith(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{UnownedCode}: Windows stretches this window of process {owner} to the scale of its " +
                    $"monitor, so it is never composed: waiting changes nothing. Instead, {screen} " +
                    $"capture_screenshot with captureSource=\"screen\" on it, then pass x and y of that image " +
                    $"(with its captureId when it returns one). Nothing was sent."),
                new { code = UnownedCode, captureId, processId = owner, retryable = false });
        }
        return OperationResult.FailureWith(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{UnownedCode}: this window of process {owner} gave no pixels (it does not respond, " +
                $"cannot be printed or is stretched by Windows). Wait and call observe_desktop again, or " +
                $"{screen} capture_screenshot with captureSource=\"screen\". Nothing was sent."),
            new { code = UnownedCode, captureId, processId = owner, retryable = true });
    }

    private static OperationResult OtherProcess(string captureId, int owner, int processId) =>
        OperationResult.FailureWith(
            $"{UnownedCode}: {PassOwner(owner, processId)}",
            new { code = UnownedCode, captureId, processId = owner });

    private static OperationResult WrongProcess(string captureId, int owner, int processId) =>
        OperationResult.FailureWith(
            $"{StaleCode}: {PassOwner(owner, processId)}",
            new { code = StaleCode, captureId, reason = ProcessReason, processId = owner });

    private static string PassOwner(int owner, int processId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"the pixel is on a window of process {owner}, not of process {processId}: pass processId={owner} " +
            $"with the same captureId. Nothing was sent.");

    private static OperationResult Unknown(string captureId) =>
        OperationResult.FailureWith(
            $"{UnknownCode}: captureId is unknown or expired. Capture again. Nothing was sent.",
            new { code = UnknownCode, captureId });

    private static string? StaleReason(
        WindowIdentity window, DateTime? startedAt, CaptureWindowState? state, int processId, string? windowTitle)
    {
        if (state is null)
        {
            return ClosedReason;
        }
        if (processId != window.ProcessId || state.ProcessId != window.ProcessId ||
            state.ProcessStartTimeUtc != startedAt)
        {
            return ProcessReason;
        }
        if (state.Bounds.Width != window.Bounds.Width || state.Bounds.Height != window.Bounds.Height)
        {
            return SizeReason;
        }
        return string.IsNullOrWhiteSpace(windowTitle) ||
               state.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase)
            ? null
            : TitleReason;
    }

    private abstract record Entry(int ImageWidth, int ImageHeight);

    private sealed record WindowEntry(
        WindowIdentity Window,
        DateTime? ProcessStartTimeUtc,
        WindowRegion Region,
        int ImageWidth,
        int ImageHeight) : Entry(ImageWidth, ImageHeight);

    private sealed record MonitorEntry(
        WindowBounds Monitor,
        IReadOnlyList<MonitorWindow> Windows,
        int ImageWidth,
        int ImageHeight) : Entry(ImageWidth, ImageHeight);

    private sealed record MonitorWindow(
        WindowIdentity Window, DateTime? ProcessStartTimeUtc, WindowBounds Area, bool Flat, bool Masked,
        bool Stretched);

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
