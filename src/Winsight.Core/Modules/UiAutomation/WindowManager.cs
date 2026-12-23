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

using System.Diagnostics;
using System.Runtime.InteropServices;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Core.Modules.UiAutomation;

internal interface IWindowSurface
{
    int? OwnerOf(long windowHandle);
    List<(IntPtr Handle, string Title)> VisibleWindows(int processId);
    IDisposable AcquireInputLease();
    WindowFocusResult Focus(IntPtr window, string title, int processId);
    (string State, WindowBounds Bounds)? Read(IntPtr window);
}

/// <summary>Window operations accepted by <see cref="WindowManager"/>.</summary>
public enum WindowAction
{
    Move,
    Resize,
    SetBounds,
    Maximize,
    Minimize,
    Restore,
    Activate,
}

/// <summary>Parses wire-format window action names.</summary>
public static class WindowActionParser
{
    private static readonly Dictionary<string, WindowAction> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["move"] = WindowAction.Move,
        ["resize"] = WindowAction.Resize,
        ["setbounds"] = WindowAction.SetBounds,
        ["maximize"] = WindowAction.Maximize,
        ["minimize"] = WindowAction.Minimize,
        ["restore"] = WindowAction.Restore,
        ["activate"] = WindowAction.Activate,
    };

    public const string AcceptedValues = "move, resize, set_bounds, maximize, minimize, restore, activate";

    public static bool TryParse(string? raw, out WindowAction action) =>
        Names.TryGetValue((raw ?? string.Empty).Trim().Replace("_", string.Empty, StringComparison.Ordinal), out action);

    /// <summary>Null when the action has the coordinates it needs, otherwise what is missing.</summary>
    public static string? ValidateArguments(WindowAction action, int? x, int? y, int? width, int? height)
    {
        bool needsPosition = action is WindowAction.Move or WindowAction.SetBounds;
        bool needsSize = action is WindowAction.Resize or WindowAction.SetBounds;
        if (needsPosition && (x is null || y is null))
        {
            return "x and y are required for move and set_bounds.";
        }
        if (needsSize && (width is null || height is null))
        {
            return "width and height are required for resize and set_bounds.";
        }
        if (needsSize && (width <= 0 || height <= 0))
        {
            return "width and height must be positive.";
        }
        return null;
    }
}

/// <summary>
/// Moves, resizes, maximizes, minimizes and restores a top-level window of
/// the target process, then reports the state the window settled in.
/// Requests are posted asynchronously (ShowWindowAsync, SWP_ASYNCWINDOWPOS),
/// so a busy UI thread cannot block the caller; the result is read once the
/// window reaches the requested state or the settle timeout elapses.
/// </summary>
public sealed class WindowManager
{
    public const string StateNormal = "normal";
    public const string StateMaximized = "maximized";
    public const string StateMinimized = "minimized";

    private const int SettleTimeoutMs = 2000;
    private const int SettlePollMs = 50;
    private const int ShowMaximize = 3;
    private const int ShowMinimize = 6;
    private const int ShowRestore = 9;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpAsyncWindowPos = 0x4000;

    private readonly IWindowSurface _surface;

    public WindowManager()
        : this(NativeWindowSurface.Instance)
    {
    }

    internal WindowManager(IWindowSurface surface)
    {
        _surface = surface;
    }

    /// <summary>The process of a visible top-level window, or null when the handle is not one.</summary>
    public int? WindowProcessId(long windowHandle) => _surface.OwnerOf(windowHandle);

    /// <summary>
    /// Apply <paramref name="action"/> to the process main window, or to the
    /// first window whose title contains <paramref name="windowTitle"/>.
    /// Moving or resizing a maximized or minimized window restores it first.
    /// <paramref name="windowHandle"/> names one window of the process instead.
    /// </summary>
    public OperationResult Apply(
        int processId,
        WindowAction action,
        int? x = null,
        int? y = null,
        int? width = null,
        int? height = null,
        string? windowTitle = null,
        long? windowHandle = null) =>
        Apply(processId, action, x, y, width, height, windowTitle, windowHandle, out _);

    /// <summary>
    /// The same, telling which window was picked whatever the outcome: a failed action may
    /// already have restored it. Null when no window was picked.
    /// </summary>
    public OperationResult Apply(
        int processId,
        WindowAction action,
        int? x,
        int? y,
        int? width,
        int? height,
        string? windowTitle,
        long? windowHandle,
        out long? pickedHandle)
    {
        pickedHandle = null;
        string? invalid = WindowActionParser.ValidateArguments(action, x, y, width, height);
        if (invalid is not null)
        {
            return OperationResult.Failure(invalid);
        }

        (IntPtr handle, string title, OperationResult? refused) = Pick(processId, windowTitle, windowHandle);
        if (refused is not null)
        {
            return refused;
        }
        pickedHandle = handle.ToInt64();
        if (action == WindowAction.Activate)
        {
            return Activate(processId, handle, title, windowHandle);
        }

        switch (action)
        {
            case WindowAction.Maximize:
                ShowWindowAsync(handle, ShowMaximize);
                break;
            case WindowAction.Minimize:
                ShowWindowAsync(handle, ShowMinimize);
                break;
            case WindowAction.Restore:
                // SW_RESTORE on a window minimized from the maximized state brings
                // it back maximized; a second restore returns it to normal bounds.
                ShowWindowAsync(handle, ShowRestore);
                WaitUntil(() => ReadState(handle) != StateMinimized);
                if (ReadState(handle) == StateMaximized)
                {
                    ShowWindowAsync(handle, ShowRestore);
                }
                break;
            default:
                if (ReadState(handle) != StateNormal)
                {
                    ShowWindowAsync(handle, ShowRestore);
                    WaitUntil(() => ReadState(handle) == StateNormal);
                }
                uint flags = SwpNoZOrder | SwpNoActivate | SwpAsyncWindowPos;
                if (action == WindowAction.Move)
                {
                    flags |= SwpNoSize;
                }
                if (action == WindowAction.Resize)
                {
                    flags |= SwpNoMove;
                }
                if (!SetWindowPos(handle, IntPtr.Zero, x ?? 0, y ?? 0, width ?? 0, height ?? 0, flags))
                {
                    return OperationResult.Failure(
                        $"SetWindowPos failed for window 0x{handle.ToInt64():x} (Win32 error {Marshal.GetLastWin32Error()}).");
                }
                break;
        }

        bool settled = WaitUntil(() => Matches(handle, action, x, y, width, height));
        // The show state flips before the frame is laid out (a restore from
        // maximized reads "normal" with the maximized bounds for a moment), so
        // report the bounds only once two consecutive reads agree.
        WaitForStableBounds(handle);
        if (!GetWindowRect(handle, out NativeRect rect))
        {
            return OperationResult.Failure($"The window 0x{handle.ToInt64():x} closed during {action}.");
        }
        return OperationResult.OkWith(new WindowStateResult(
            handle.ToInt64(),
            title,
            action.ToString(),
            ReadState(handle),
            rect.Left,
            rect.Top,
            rect.Right - rect.Left,
            rect.Bottom - rect.Top,
            settled));
    }

    /// <summary>Whether the window still exists and is not minimized.</summary>
    public bool IsOnScreen(long windowHandle) =>
        _surface.Read(new IntPtr(windowHandle)) is { } shown && shown.State != StateMinimized;

    private (IntPtr Handle, string Title, OperationResult? Refused) Pick(
        int processId, string? windowTitle, long? windowHandle)
    {
        if (windowHandle is { } requested)
        {
            if (!string.IsNullOrWhiteSpace(windowTitle))
            {
                return (default, string.Empty, OperationResult.FailureWith(
                    "Pass windowHandle or windowTitle, not both.",
                    new { code = FailureClassifier.InvalidArgumentsCode }));
            }
            if (WindowHandleCheck.Refusal(requested, processId, _surface.OwnerOf(requested)) is { } refused)
            {
                return (default, string.Empty, refused);
            }
            IntPtr wanted = new(requested);
            string name = _surface.VisibleWindows(processId).FirstOrDefault(w => w.Handle == wanted).Title;
            return (wanted, name ?? string.Empty, null);
        }

        List<(IntPtr Handle, string Title)> candidates = WindowGeometry.FilterByTitle(
            _surface.VisibleWindows(processId), windowTitle);
        if (candidates.Count == 0)
        {
            return (default, string.Empty, OperationResult.Failure(string.IsNullOrWhiteSpace(windowTitle)
                ? $"No top-level window found for process {processId}."
                : $"No window of process {processId} has a title containing \"{windowTitle}\"."));
        }
        (IntPtr handle, string title) = string.IsNullOrWhiteSpace(windowTitle)
            ? NativeWindowEnumerator.PreferMainWindow(processId, candidates)[0]
            : NativeWindowEnumerator.PreferPrimary(candidates)[0];
        return (handle, title, null);
    }

    // Taking the foreground is input: the lease makes it yield to the person, the lock and the stop switch.
    private OperationResult Activate(int processId, IntPtr handle, string title, long? windowHandle)
    {
        using IDisposable lease = _surface.AcquireInputLease();
        if (windowHandle is { } requested &&
            WindowHandleCheck.Refusal(requested, processId, _surface.OwnerOf(requested)) is { } refused)
        {
            return refused;
        }
        WindowFocusResult focus = _surface.Focus(handle, title, processId);
        if (!focus.Success)
        {
            return focus.ToOperationResult();
        }
        if (_surface.Read(handle) is not { } shown)
        {
            return OperationResult.Failure($"The window 0x{handle.ToInt64():x} closed during {WindowAction.Activate}.");
        }
        return OperationResult.OkWith(new WindowStateResult(
            handle.ToInt64(),
            title,
            WindowAction.Activate.ToString(),
            shown.State,
            shown.Bounds.Left,
            shown.Bounds.Top,
            shown.Bounds.Width,
            shown.Bounds.Height,
            MatchesRequest: true,
            Foreground: true));
    }

    private sealed class NativeWindowSurface : IWindowSurface
    {
        public static readonly NativeWindowSurface Instance = new();

        public int? OwnerOf(long windowHandle) => WindowHandleCheck.OwnerOf(windowHandle);

        public List<(IntPtr Handle, string Title)> VisibleWindows(int processId) =>
            NativeWindowEnumerator.VisibleTopLevelWindows(processId);

        public IDisposable AcquireInputLease() => DesktopInputLease.Acquire();

        public WindowFocusResult Focus(IntPtr window, string title, int processId) =>
            WindowFocus.FocusWindow(window, title, processId);

        public (string State, WindowBounds Bounds)? Read(IntPtr window) =>
            GetWindowRect(window, out NativeRect rect)
                ? (ReadState(window), new WindowBounds(
                    rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top))
                : null;
    }

    private static bool Matches(IntPtr handle, WindowAction action, int? x, int? y, int? width, int? height)
    {
        string state = ReadState(handle);
        if (!GetWindowRect(handle, out NativeRect rect))
        {
            return false;
        }
        bool position = x is null || (rect.Left == x && rect.Top == y);
        bool size = width is null || (rect.Right - rect.Left == width && rect.Bottom - rect.Top == height);
        return action switch
        {
            WindowAction.Maximize => state == StateMaximized,
            WindowAction.Minimize => state == StateMinimized,
            WindowAction.Restore => state == StateNormal,
            WindowAction.Move => state == StateNormal && position,
            WindowAction.Resize => state == StateNormal && size,
            _ => state == StateNormal && position && size,
        };
    }

    private static bool WaitUntil(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds <= SettleTimeoutMs)
        {
            if (condition())
            {
                return true;
            }
            Thread.Sleep(SettlePollMs);
        }
        return condition();
    }

    private static void WaitForStableBounds(IntPtr handle)
    {
        GetWindowRect(handle, out NativeRect previous);
        WaitUntil(() =>
        {
            Thread.Sleep(SettlePollMs);
            bool read = GetWindowRect(handle, out NativeRect current);
            bool stable = read && current.Equals(previous);
            previous = current;
            return stable || !read;
        });
    }

    private static string ReadState(IntPtr handle) =>
        IsIconic(handle) ? StateMinimized : IsZoomed(handle) ? StateMaximized : StateNormal;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);
}
