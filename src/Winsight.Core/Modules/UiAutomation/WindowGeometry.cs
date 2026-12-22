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
using Winsight.Core.Models;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Resolves the screen-space bounds of a process window. The window selection
/// mirrors <c>WindowCapture.Capture</c> (topmost visible window that is not a
/// transient overlay, optionally scoped by a title substring), so a point
/// grounded against that capture maps back through the same window origin.
/// </summary>
public static class WindowGeometry
{
    private const uint RootAncestor = 2;
    private const uint RootOwnerAncestor = 3;
    private const uint OwnerRelation = 4;

    private const string ModalDialogAdvice =
        "A dialog of the application is in front: answer or close it first, then retry.";

    internal const string PointOccludedCode = "point_occluded";
    internal const string PointOutOfBoundsCode = "point_out_of_bounds";

    /// <summary>Resolve a window identity, optionally containing a screen-space point.</summary>
    public static bool TryResolveWindow(
        int processId,
        string? windowTitle,
        out WindowIdentity window,
        out string? error,
        System.Drawing.Point? screenPoint = null)
    {
        window = default!;
        List<(IntPtr Handle, string Title)> candidates = FilterByTitle(
            NativeWindowEnumerator.VisibleTopLevelWindows(processId), windowTitle);
        // A point belongs to whichever window is on top of it, overlay or not;
        // without a point, an open tooltip or menu must not become the frame.
        if (screenPoint is null)
        {
            candidates = NativeWindowEnumerator.PreferPrimary(candidates);
        }
        foreach ((IntPtr handle, _) in candidates)
        {
            if (TryReadBounds(handle, out WindowBounds bounds) &&
                (screenPoint is null || ContainsScreenPoint(bounds, screenPoint.Value.X, screenPoint.Value.Y)))
            {
                window = new WindowIdentity(processId, handle.ToInt64(), bounds);
                error = null;
                return true;
            }
        }
        error = $"No matching visible window in process {processId}" +
            (screenPoint is null ? "." : $" contains screen point ({screenPoint.Value.X}, {screenPoint.Value.Y}).");
        return false;
    }

    /// <summary>Refuse a disappeared, hidden, disabled, or moved/resized window; never choose a replacement.</summary>
    public static bool TryValidate(WindowIdentity window, out string? error)
    {
        ArgumentNullException.ThrowIfNull(window);
        IntPtr handle = new(window.Handle);
        uint thread = GetWindowThreadProcessId(handle, out uint owner);
        if (thread == 0 || owner != window.ProcessId || !IsWindowVisible(handle) || !IsWindowEnabled(handle) ||
            !TryReadBounds(handle, out WindowBounds current) || current != window.Bounds)
        {
            error = "The captured target window is unavailable or its geometry changed. Capture again before acting.";
            return false;
        }
        error = null;
        return true;
    }

    /// <summary>
    /// Null when physical input at the point reaches the intended process and
    /// window, else the refusal, naming what is in the way.
    /// </summary>
    internal static OperationResult? CheckPointRecipient(
        WindowIdentity window, int x, int y, bool allowOtherWindow, string advice, string context = "")
    {
        if (!TryValidate(window, out string? error))
        {
            return OperationResult.Failure(context + error);
        }
        PointRecipient recipient = ReadRecipient(x, y);
        return PointRecipientPolicy.Accepts(recipient, window.ProcessId, window.Handle, allowOtherWindow)
            ? null
            : Occluded(recipient, advice, context);
    }

    /// <summary>
    /// Null when input at the point reaches an element hosted by
    /// <paramref name="hostRoot"/> and found in <paramref name="matchedWindow"/>;
    /// see <see cref="PointRecipientPolicy.AcceptsForElement"/>.
    /// </summary>
    internal static OperationResult? CheckElementRecipient(
        long hostRoot, long matchedWindow, int x, int y, string advice)
    {
        PointRecipient recipient = ReadRecipient(x, y);
        long matchedRoot = RootOf(matchedWindow);
        bool enabled = IsWindowEnabled(new IntPtr(hostRoot != 0 ? hostRoot : matchedRoot));
        bool Accepts(bool elementWindowEnabled) => PointRecipientPolicy.AcceptsForElement(
            recipient.Root, hostRoot, matchedRoot, elementWindowEnabled,
            window => GetWindow(new IntPtr(window), OwnerRelation).ToInt64());
        if (Accepts(enabled))
        {
            return null;
        }
        // Refused only because the element's window is disabled: the cover is its modal dialog.
        return Occluded(recipient, !enabled && Accepts(true) ? ModalDialogAdvice : advice, string.Empty);
    }

    /// <summary>Refusal for a window-relative point that does not lie inside the window.</summary>
    internal static OperationResult OutOfBounds(string detail, WindowBounds bounds) =>
        OperationResult.FailureWith(
            $"{PointOutOfBoundsCode}: {detail}",
            new { code = PointOutOfBoundsCode, width = bounds.Width, height = bounds.Height });

    /// <summary>The top-level window the handle is parented into; 0 when there is none.</summary>
    internal static long RootOf(long window) =>
        window == 0 ? 0 : GetAncestor(new IntPtr(window), RootAncestor).ToInt64();

    /// <summary>Whether two windows belong to one owner family (a window, its popups and its dialogs).</summary>
    internal static bool SharesRootOwner(IntPtr first, long second)
    {
        if (first == IntPtr.Zero || second == 0)
        {
            return false;
        }
        IntPtr owner = GetAncestor(first, RootOwnerAncestor);
        return owner != IntPtr.Zero && owner == GetAncestor(new IntPtr(second), RootOwnerAncestor);
    }

    // The covering window's title is left out: it belongs to another application.
    private static OperationResult Occluded(PointRecipient recipient, string advice, string context)
    {
        long handle = recipient.Root != 0 ? recipient.Root : recipient.Recipient;
        uint processId = recipient.Root != 0 ? recipient.RootProcessId : recipient.RecipientProcessId;
        string? processName = ReadProcessName(processId);
        return OperationResult.FailureWith(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{PointOccludedCode}: {context}The click point is occluded or belongs to another window/process " +
                $"(window 0x{handle:x} of {processName ?? "an unknown process"}, PID {processId}). {advice}"),
            new
            {
                code = PointOccludedCode,
                occluderHandle = handle,
                occluderProcessId = processId,
                occluderProcessName = processName,
            });
    }

    private static string? ReadProcessName(uint processId)
    {
        if (processId == 0)
        {
            return null;
        }
        try
        {
            using Process process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static PointRecipient ReadRecipient(int x, int y)
    {
        IntPtr recipient = WindowFromPoint(new NativePoint { X = x, Y = y });
        if (recipient == IntPtr.Zero)
        {
            return default;
        }
        uint recipientOwner = GetWindowThreadProcessId(recipient, out uint owner) == 0 ? 0 : owner;
        IntPtr root = GetAncestor(recipient, RootAncestor);
        uint rootOwner = root == IntPtr.Zero || GetWindowThreadProcessId(root, out uint rootProcess) == 0
            ? 0
            : rootProcess;
        return new PointRecipient(recipient.ToInt64(), recipientOwner, root.ToInt64(), rootOwner);
    }

    /// <summary>
    /// Resolve the bounds of the topmost visible window of the process that is
    /// not a transient overlay, or the topmost window whose title contains
    /// <paramref name="windowTitle"/>.
    /// Returns false with a descriptive <paramref name="error"/> when no
    /// matching window exists or its rectangle cannot be read.
    /// </summary>
    public static bool TryResolveTopmostBounds(
        int processId,
        string? windowTitle,
        out WindowBounds bounds,
        out string? error)
    {
        bounds = default!;
        error = null;

        List<(IntPtr Handle, string Title)> windows =
            NativeWindowEnumerator.VisibleTopLevelWindows(processId);
        List<(IntPtr Handle, string Title)> candidates = FilterByTitle(windows, windowTitle);

        if (candidates.Count == 0)
        {
            error = string.IsNullOrWhiteSpace(windowTitle) || windows.Count == 0
                ? $"No top-level window found for process {processId}."
                : $"No window of process {processId} has a title containing \"{windowTitle}\". " +
                  $"Available windows: {string.Join(", ", windows.Select(w => $"\"{w.Title}\""))}.";
            return false;
        }

        // EnumWindows returns top-level windows in z-order, topmost first;
        // transient overlays (tooltips, menus) move behind the others.
        IntPtr hwnd = NativeWindowEnumerator.PreferPrimary(candidates)[0].Handle;
        if (!TryReadBounds(hwnd, out bounds))
        {
            error = $"GetWindowRect failed for window 0x{hwnd.ToInt64():x} (process {processId}).";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Resolve the visible process window that contains an absolute screen point.
    /// For screen-space input this is safer than using the topmost process window:
    /// transient popups can be topmost while the clicked point still belongs to
    /// the main target window.
    /// </summary>
    public static bool TryResolveBoundsContainingPoint(
        int processId,
        string? windowTitle,
        int screenX,
        int screenY,
        out WindowBounds bounds,
        out string? error)
    {
        bounds = default!;
        error = null;

        List<(IntPtr Handle, string Title)> windows =
            NativeWindowEnumerator.VisibleTopLevelWindows(processId);
        List<(IntPtr Handle, string Title)> candidates = FilterByTitle(windows, windowTitle);

        if (candidates.Count == 0)
        {
            error = string.IsNullOrWhiteSpace(windowTitle) || windows.Count == 0
                ? $"No top-level window found for process {processId}."
                : $"No window of process {processId} has a title containing \"{windowTitle}\". " +
                  $"Available windows: {string.Join(", ", windows.Select(w => $"\"{w.Title}\""))}.";
            return false;
        }

        List<WindowBounds> candidateBounds = new(candidates.Count);
        foreach ((IntPtr handle, _) in candidates)
        {
            if (!TryReadBounds(handle, out WindowBounds candidate))
            {
                continue;
            }

            candidateBounds.Add(candidate);
            if (ContainsScreenPoint(candidate, screenX, screenY))
            {
                bounds = candidate;
                return true;
            }
        }

        error = candidateBounds.Count == 0
            ? $"Could not read any window bounds for process {processId}."
            : $"Screen-space point ({screenX}, {screenY}) is outside every visible target window. " +
              $"Available bounds: {string.Join(", ", candidateBounds.Select(FormatBounds))}. " +
              "Use window-relative coordinates, pass windowTitle for the intended window, or set " +
              "allowOutOfWindow=true intentionally.";
        return false;
    }

    /// <summary>
    /// Filters visible top-level windows by a case-insensitive title substring.
    /// Single-sourced so window-scoped capture and coordinate mapping resolve the
    /// same window: the screen coordinates returned for a visually grounded point
    /// must map against the window that was captured.
    /// </summary>
    internal static List<(IntPtr Handle, string Title)> FilterByTitle(
        List<(IntPtr Handle, string Title)> windows,
        string? windowTitle)
    {
        return string.IsNullOrWhiteSpace(windowTitle)
            ? windows
            : windows
                .Where(window => window.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase))
                .ToList();
    }

    private static bool TryReadBounds(IntPtr hwnd, out WindowBounds bounds)
    {
        bounds = default!;
        if (!GetWindowRect(hwnd, out Rect rect))
        {
            return false;
        }

        bounds = new WindowBounds(
            Left: rect.Left,
            Top: rect.Top,
            Width: rect.Right - rect.Left,
            Height: rect.Bottom - rect.Top);
        return true;
    }

    private static bool ContainsScreenPoint(WindowBounds bounds, int screenX, int screenY) =>
        WindowPointMapper.Contains(
            bounds.Width,
            bounds.Height,
            screenX - bounds.Left,
            screenY - bounds.Top);

    private static string FormatBounds(WindowBounds bounds) =>
        $"left={bounds.Left}, top={bounds.Top}, width={bounds.Width}, height={bounds.Height}";

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
