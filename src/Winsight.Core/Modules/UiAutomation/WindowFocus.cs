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
using Winsight.Core.Models;

namespace Winsight.Core.Modules.UiAutomation;

internal sealed record WindowFocusResult(
    bool Success,
    string? Error,
    IntPtr WindowHandle,
    string WindowTitle)
{
    /// <summary>The desktop refusal behind the failure, with the data a caller needs to retry.</summary>
    public OperationResult? Refusal { get; init; }

    public OperationResult ToOperationResult() => Refusal ?? OperationResult.Failure(Error!);

    public static WindowFocusResult Ok(IntPtr windowHandle, string windowTitle) =>
        new(true, null, windowHandle, windowTitle);

    public static WindowFocusResult Failure(string error, IntPtr windowHandle = default, string windowTitle = "") =>
        new(false, error, windowHandle, windowTitle);
}

internal static class WindowFocus
{
    private const int FocusTimeoutMs = 1000;
    private const int FocusPollIntervalMs = 25;
    private const int RestoreTimeoutMs = 2000;
    private const int ForegroundProbeTimeoutMs = 500;
    // Windows calls a window hung after five seconds without reading its messages;
    // a target merely busy after the previous action is waited for.
    private const int TargetProbeTimeoutMs = 5000;
    // Past this the target made us wait, long enough for a person to have come back.
    private const int ProbeWaitRecheckMs = 50;
    private const string TargetNotRespondingCode = "target_not_responding";
    private const string WindowNotRestoredCode = "window_not_restored";

    internal static WindowFocusResult FocusProcessWindow(int processId, string? windowTitle)
    {
        List<(IntPtr Handle, string Title)> windows =
            NativeWindowEnumerator.VisibleTopLevelWindows(processId);
        List<(IntPtr Handle, string Title)> candidates = string.IsNullOrEmpty(windowTitle)
            ? windows
            : windows
                .Where(w => w.Title.Contains(windowTitle, StringComparison.OrdinalIgnoreCase))
                .ToList();

        if (candidates.Count == 0)
        {
            if (string.IsNullOrEmpty(windowTitle) || windows.Count == 0)
            {
                return WindowFocusResult.Failure(
                    $"No top-level window found for process {processId}.");
            }

            string titles = string.Join(", ", windows.Select(w => $"\"{w.Title}\""));
            return WindowFocusResult.Failure(
                $"No window of process {processId} has a title containing \"{windowTitle}\". " +
                $"Available titles: {titles}.");
        }

        // An open tooltip or menu is topmost but cannot take the foreground
        // (WS_EX_NOACTIVATE); focus the window behind it instead.
        (IntPtr handle, string title) = NativeWindowEnumerator.PreferPrimary(candidates)[0];
        return FocusWindow(handle, title, processId);
    }

    internal static WindowFocusResult FocusWindow(
        IntPtr windowHandle,
        string windowTitle,
        int processId) =>
        FocusWindow(windowHandle, windowTitle, processId, NativeWindowFocusBackend.Instance);

    internal static WindowFocusResult FocusWindow(
        IntPtr windowHandle,
        string windowTitle,
        int processId,
        IWindowFocusBackend backend)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return WindowFocusResult.Failure(
                $"Cannot focus window \"{windowTitle}\" in process {processId}: native handle is zero.",
                windowHandle,
                windowTitle);
        }

        // The calls below are synchronous and made while input queues are attached:
        // against a hung window they would block without limit, lease held.
        if (ProbeTarget(windowHandle, windowTitle, processId, backend) is { } notProbed)
        {
            return notProbed;
        }

        // Only a minimized window: restoring a maximized one would change every coordinate the caller holds.
        if (backend.IsIconic(windowHandle))
        {
            backend.RestoreAsync(windowHandle);
            if (!WaitUntilRestored(windowHandle, backend))
            {
                return WindowFocusResult.Failure(
                    $"{WindowNotRestoredCode}: window 0x{windowHandle.ToInt64():x} (\"{windowTitle}\", process " +
                    $"{processId}) was not restored after {RestoreTimeoutMs} ms.",
                    windowHandle,
                    windowTitle);
            }
        }

        uint currentThread = backend.CurrentThreadId;
        uint targetThread = backend.ThreadOf(windowHandle);
        IntPtr initialForeground = backend.ForegroundWindow;
        uint foregroundThread = initialForeground == IntPtr.Zero ? 0 : backend.ThreadOf(initialForeground);
        bool attachedTarget = targetThread != 0 &&
            targetThread != currentThread &&
            backend.Attach(currentThread, targetThread, attach: true);
        bool attachedForeground = foregroundThread != 0 &&
            foregroundThread != currentThread &&
            foregroundThread != targetThread &&
            backend.IsResponding(initialForeground, ForegroundProbeTimeoutMs) &&
            backend.Attach(currentThread, foregroundThread, attach: true);
        bool setForegroundRequested;
        try
        {
            setForegroundRequested = backend.Raise(windowHandle);
        }
        finally
        {
            if (attachedForeground)
            {
                backend.Attach(currentThread, foregroundThread, attach: false);
            }
            if (attachedTarget)
            {
                backend.Attach(currentThread, targetThread, attach: false);
            }
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds <= FocusTimeoutMs)
        {
            IntPtr foreground = backend.ForegroundWindow;
            if (foreground == windowHandle)
            {
                return WindowFocusResult.Ok(windowHandle, windowTitle);
            }
            backend.Wait(FocusPollIntervalMs);
        }

        IntPtr currentForeground = backend.ForegroundWindow;
        return WindowFocusResult.Failure(
            $"Focus did not move to window 0x{windowHandle.ToInt64():x} " +
            $"(\"{windowTitle}\", process {processId}) after {FocusTimeoutMs} ms. " +
            $"SetForegroundWindow returned {setForegroundRequested}; current foreground is " +
            $"0x{currentForeground.ToInt64():x}.",
            windowHandle,
            windowTitle);
    }

    // Null when the target answers and the desktop may still be taken. The calls that
    // follow take the foreground, so the activity checked before a long wait is checked again.
    private static WindowFocusResult? ProbeTarget(
        IntPtr windowHandle,
        string windowTitle,
        int processId,
        IWindowFocusBackend backend)
    {
        using IDisposable silent = backend.BeginSilentWait();
        long probeStarted = backend.Milliseconds;
        if (!backend.IsResponding(windowHandle, TargetProbeTimeoutMs))
        {
            return WindowFocusResult.Failure(
                $"{TargetNotRespondingCode}: window 0x{windowHandle.ToInt64():x} (\"{windowTitle}\", process " +
                $"{processId}) does not answer messages, so it was not brought to the foreground.",
                windowHandle,
                windowTitle);
        }
        if (backend.Milliseconds - probeStarted >= ProbeWaitRecheckMs &&
            backend.RefusalAfterWait() is { } refusal)
        {
            return WindowFocusResult.Failure(refusal.Error!, windowHandle, windowTitle) with { Refusal = refusal };
        }
        return null;
    }

    // Callers read the bounds right after: wait until the frame stops changing.
    private static bool WaitUntilRestored(IntPtr windowHandle, IWindowFocusBackend backend)
    {
        WindowBounds? previous = null;
        for (int waited = 0; waited <= RestoreTimeoutMs; waited += FocusPollIntervalMs)
        {
            backend.Wait(FocusPollIntervalMs);
            if (backend.IsIconic(windowHandle))
            {
                continue;
            }
            WindowBounds? current = backend.Bounds(windowHandle);
            if (current is not null && current == previous)
            {
                return true;
            }
            previous = current;
        }
        return false;
    }
}
