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

using System.Runtime.InteropServices;
using Winsight.Core.Models;
using Winsight.Core.Modules.UserActivity;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>The window operations bringing a window to the front is made of; replaced by a recorder in tests.</summary>
internal interface IWindowFocusBackend
{
    uint CurrentThreadId { get; }

    IntPtr ForegroundWindow { get; }

    uint ThreadOf(IntPtr window);

    /// <summary>False when the thread owning the window does not answer messages.</summary>
    bool IsResponding(IntPtr window, int timeoutMs);

    bool IsIconic(IntPtr window);

    WindowBounds? Bounds(IntPtr window);

    /// <summary>Ask a minimized window to restore, without waiting for its thread.</summary>
    void RestoreAsync(IntPtr window);

    /// <summary>Bring the window on top and ask for the foreground; returns what SetForegroundWindow said.</summary>
    bool Raise(IntPtr window);

    bool Attach(uint thread, uint to, bool attach);

    void Wait(int milliseconds);

    /// <summary>Monotonic milliseconds, to tell whether the target made us wait.</summary>
    long Milliseconds { get; }

    /// <summary>The tick of the last input Windows saw.</summary>
    uint LastInputTick { get; }

    /// <summary>
    /// The <c>session_locked</c> or <c>user_active</c> refusal that now applies, or
    /// null. <paramref name="inputTickBeforeWait"/> was read before the wait.
    /// </summary>
    OperationResult? RefusalAfterWait(uint inputTickBeforeWait);
}

internal sealed class NativeWindowFocusBackend : IWindowFocusBackend
{
    public static readonly NativeWindowFocusBackend Instance = new();

    private const int ShowRestore = 9;
    private const uint WmNull = 0;
    private const uint AbortIfHung = 0x0002;
    private const int ErrorAccessDenied = 5;

    public uint CurrentThreadId => NativeMethods.GetCurrentThreadId();

    public IntPtr ForegroundWindow => NativeMethods.GetForegroundWindow();

    public uint ThreadOf(IntPtr window) => NativeMethods.GetWindowThreadProcessId(window, out _);

    // UIPI denies the probe to a window of higher integrity, which says nothing about a hang.
    public bool IsResponding(IntPtr window, int timeoutMs) =>
        NativeMethods.SendMessageTimeout(
            window, WmNull, IntPtr.Zero, IntPtr.Zero, AbortIfHung, (uint)timeoutMs, out _) != IntPtr.Zero ||
        Marshal.GetLastWin32Error() == ErrorAccessDenied;

    public bool IsIconic(IntPtr window) => NativeMethods.IsIconic(window);

    public WindowBounds? Bounds(IntPtr window) =>
        NativeMethods.GetWindowRect(window, out Rect rect)
            ? new WindowBounds(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top)
            : null;

    public void RestoreAsync(IntPtr window) => NativeMethods.ShowWindowAsync(window, ShowRestore);

    public bool Raise(IntPtr window)
    {
        NativeMethods.BringWindowToTop(window);
        bool requested = NativeMethods.SetForegroundWindow(window);
        NativeMethods.SetFocus(window);
        return requested;
    }

    public bool Attach(uint thread, uint to, bool attach) => NativeMethods.AttachThreadInput(thread, to, attach);

    public void Wait(int milliseconds) => Thread.Sleep(milliseconds);

    public long Milliseconds => Environment.TickCount64;

    public uint LastInputTick =>
        UserActivityMonitor.ReadLastInputTick();

    public OperationResult? RefusalAfterWait(uint inputTickBeforeWait)
    {
        if (UserActivityPolicy.EvaluateSessionLock() is { } locked)
        {
            return UserActivityRefusals.ToResult(locked);
        }
        uint now = UserActivityMonitor.TickNow();
        YieldRefusal? active = UserActivityAfterWait.Evaluate(
            UserActivityPolicy.YieldToUserMs, inputTickBeforeWait, LastInputTick, now,
            UserActivityMonitor.ReadHumanIdleMs, InputLedger.RecordHuman, UserActivityPolicy.IsYieldOverridden);
        return active is null ? null : UserActivityRefusals.ToResult(active);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
        public static extern IntPtr SendMessageTimeout(
            IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeoutMs, out IntPtr result);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);
    }
}
