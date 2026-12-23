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
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;

namespace Winsight.Core.Modules.Desktop;

/// <summary>Monitors through GDI, windows through EnumWindows, in physical pixels.</summary>
[SupportedOSPlatform("windows")]
internal sealed class Win32DesktopReader : IDesktopReader
{
    private const int MaxTitleLength = 512;
    private const int MaxClassNameLength = 256;
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExLayered = 0x00080000L;
    private const uint MonitorInfoPrimary = 0x00000001;
    private const int EffectiveDpiType = 0;
    private const int DefaultDpi = 96;
    private const uint MonitorDefaultToNearest = 2;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr lParam);

    public IReadOnlyList<MonitorReading> ReadMonitors()
    {
        List<MonitorReading> monitors = new();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            MonitorInfo info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                int dpi = GetDpiForMonitor(monitor, EffectiveDpiType, out uint dpiX, out _) == 0
                    ? (int)dpiX
                    : DefaultDpi;
                monitors.Add(new MonitorReading(
                    (info.Flags & MonitorInfoPrimary) != 0, ToBounds(info.Monitor), ToBounds(info.Work), dpi));
            }
            return true;
        }, IntPtr.Zero);
        return monitors;
    }

    public IReadOnlyList<WindowReading> ReadWindows()
    {
        IntPtr foreground = GetForegroundWindow();
        Dictionary<uint, string> names = new();
        List<WindowReading> windows = new();
        EnumWindows((hwnd, _) =>
        {
            // A window that vanishes during the walk fails one of these reads and is skipped.
            if (IsWindowVisible(hwnd) && GetWindowThreadProcessId(hwnd, out uint processId) != 0 &&
                GetWindowRect(hwnd, out Rect rect))
            {
                if (!names.TryGetValue(processId, out string? name))
                {
                    names[processId] = name = ReadProcessName((int)processId);
                }
                long style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
                windows.Add(new WindowReading(
                    hwnd.ToInt64(),
                    (int)processId,
                    name,
                    ReadTitle(hwnd),
                    ReadClassName(hwnd),
                    ToBounds(rect),
                    Frame: WindowCapture.ReadDwmFrame(hwnd),
                    IsForeground: hwnd == foreground,
                    IsMinimized: IsIconic(hwnd),
                    IsMaximized: IsZoomed(hwnd),
                    IsCloaked: WindowCapture.IsWindowCloaked(hwnd),
                    IsToolWindow: (style & WsExToolWindow) != 0,
                    IsZeroAlpha: WindowCapture.IsZeroAlphaLayered(hwnd),
                    IsClickThrough: (style & WsExLayered) != 0 && (style & WsExTransparent) != 0,
                    IsHung: IsHungAppWindow(hwnd),
                    IsStretched: ReadStretched(hwnd)));
            }
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    // A failed read gives a value the rule rejects, so the window is drawn as before.
    private static bool ReadStretched(IntPtr hwnd)
    {
        int awareness = GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd));
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        uint monitorDpi = GetDpiForMonitor(monitor, EffectiveDpiType, out uint dpiX, out _) == 0 ? dpiX : 0;
        return WindowStretch.IsStretched(awareness, GetDpiForWindow(hwnd), monitorDpi);
    }

    private static WindowBounds ToBounds(Rect rect) =>
        new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

    private static string ReadTitle(IntPtr hwnd)
    {
        char[] buffer = new char[MaxTitleLength];
        int length = GetWindowText(hwnd, buffer, buffer.Length);
        return new string(buffer, 0, length);
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        char[] buffer = new char[MaxClassNameLength];
        int length = GetClassName(hwnd, buffer, buffer.Length);
        return new string(buffer, 0, length);
    }

    private static string ReadProcessName(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return string.Empty;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, [Out] char[] text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, [Out] char[] className, int maxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }
}
