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

namespace Winsight.Core.Modules.Processes;

/// <summary>A window reduced to what tells which application a frame shows.</summary>
internal sealed record FrameWindow(IntPtr Handle, int ProcessId, string ClassName);

/// <summary>
/// A packaged application is shown inside a window of ApplicationFrameHost: its
/// own content is a child window of another process. This names those processes.
/// </summary>
public static class FrameHostProcesses
{
    /// <summary>Process name of the shared frame host.</summary>
    public const string HostProcessName = "ApplicationFrameHost";

    /// <summary>Class of a window that shows a packaged application.</summary>
    public const string FrameWindowClass = "ApplicationFrameWindow";

    internal const string CoreWindowClass = "Windows.UI.Core.CoreWindow";
    private const int MaxClassNameLength = 256;

    private delegate bool WindowVisitor(IntPtr window, IntPtr state);

    /// <summary>
    /// The processes shown by the frames of <paramref name="frameProcessId"/>. A
    /// minimized packaged application is detached from its frame and not listed.
    /// </summary>
    public static IReadOnlyList<int> Hosted(int frameProcessId) =>
        Hosted(frameProcessId, TopLevelWindows, ChildWindows);

    /// <summary>The processes shown by one frame window.</summary>
    public static IReadOnlyList<int> HostedIn(long frameWindow) =>
        HostedIn(new IntPtr(frameWindow), OwnerOf, ChildWindows);

    /// <summary>The class of a window, or an empty string when it cannot be read.</summary>
    public static string ClassOf(long window) => ClassOf(new IntPtr(window));

    internal static IReadOnlyList<int> HostedIn(
        IntPtr frameWindow,
        Func<IntPtr, int> ownerOf,
        Func<IntPtr, IEnumerable<FrameWindow>> childWindows) =>
        Applications(childWindows(frameWindow), ownerOf(frameWindow));

    internal static IReadOnlyList<int> Hosted(
        int frameProcessId,
        Func<IEnumerable<FrameWindow>> topLevelWindows,
        Func<IntPtr, IEnumerable<FrameWindow>> childWindows) =>
        Applications(
            topLevelWindows()
                .Where(frame => frame.ProcessId == frameProcessId)
                .SelectMany(frame => childWindows(frame.Handle)),
            frameProcessId);

    // The frame host owns core windows of its own: they are no application it shows.
    private static List<int> Applications(IEnumerable<FrameWindow> children, int hostProcessId) =>
        children
            .Where(child => child.ProcessId != hostProcessId &&
                            string.Equals(child.ClassName, CoreWindowClass, StringComparison.Ordinal))
            .Select(child => child.ProcessId)
            .Distinct()
            .ToList();

    private static int OwnerOf(IntPtr window)
    {
        _ = GetWindowThreadProcessId(window, out uint processId);
        return (int)processId;
    }

    private static List<FrameWindow> TopLevelWindows()
    {
        List<FrameWindow> windows = [];
        EnumWindows((window, _) => Collect(windows, window), IntPtr.Zero);
        return windows;
    }

    private static List<FrameWindow> ChildWindows(IntPtr parent)
    {
        List<FrameWindow> windows = [];
        EnumChildWindows(parent, (window, _) => Collect(windows, window), IntPtr.Zero);
        return windows;
    }

    private static bool Collect(List<FrameWindow> windows, IntPtr window)
    {
        _ = GetWindowThreadProcessId(window, out uint processId);
        windows.Add(new FrameWindow(window, (int)processId, ClassOf(window)));
        return true;
    }

    private static string ClassOf(IntPtr window)
    {
        char[] className = new char[MaxClassNameLength];
        int length = GetClassNameW(window, className, className.Length);
        return new string(className, 0, length);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(WindowVisitor visitor, IntPtr state);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, WindowVisitor visitor, IntPtr state);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr window, [Out] char[] className, int maxLength);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
