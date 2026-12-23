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

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>What a window handle given by a caller points at.</summary>
public static class WindowHandleCheck
{
    public const string NotFoundCode = "window_not_found";
    public const string NotInProcessCode = "window_not_in_process";

    private const uint GetAncestorRoot = 2;
    private const uint WmClose = 0x0010;

    /// <summary>
    /// The failure for a handle that is not a visible top-level window of the
    /// process, or null. <paramref name="owner"/> is what the handle belongs to.
    /// </summary>
    public static OperationResult? Refusal(long windowHandle, int processId, int? owner)
    {
        if (owner == processId)
        {
            return null;
        }
        (string code, string message) = owner is null
            ? (NotFoundCode, $"No visible top-level window has the handle {windowHandle}.")
            : (NotInProcessCode, $"Window {windowHandle} belongs to process {owner}, not to process {processId}.");
        return OperationResult.FailureWith(message, new { code, windowHandle, processId, ownerProcessId = owner });
    }

    /// <summary>The process of a visible top-level window, or null when the handle is not one.</summary>
    internal static int? OwnerOf(long windowHandle)
    {
        IntPtr window = new(windowHandle);
        if (!IsWindow(window) || !IsWindowVisible(window) || GetAncestor(window, GetAncestorRoot) != window)
        {
            return null;
        }
        return GetWindowThreadProcessId(window, out uint processId) == 0 ? null : (int)processId;
    }

    internal static bool Exists(long windowHandle) => IsWindow(new IntPtr(windowHandle));

    /// <summary>Post WM_CLOSE; 0, or the Win32 error that stopped it.</summary>
    internal static int PostClose(long windowHandle) =>
        PostMessage(new IntPtr(windowHandle), WmClose, IntPtr.Zero, IntPtr.Zero) ? 0 : Marshal.GetLastWin32Error();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
