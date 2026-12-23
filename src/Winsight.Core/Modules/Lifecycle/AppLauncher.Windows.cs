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

using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Modules.Lifecycle;

public sealed partial class AppLauncher
{
    /// <summary>Process name of the shell, which shows the desktop and folder windows.</summary>
    public const string ShellProcessName = "explorer";

    private const string StillOpenCode = "still_open";
    private const int ExitSettleMs = 1_000;

    /// <summary>The process of a visible top-level window, or null when the handle is not one.</summary>
    public int? WindowProcessId(long windowHandle) => _environment.WindowOwner(windowHandle);

    /// <summary>
    /// Ask one window of a process to close and wait for it to leave the screen, destroyed
    /// or hidden. The process and its other windows are left alone.
    /// </summary>
    public OperationResult CloseWindow(int processId, long windowHandle, int timeoutMs = DefaultCloseGraceMs)
    {
        if (timeoutMs <= 0 || timeoutMs > MaxCloseGraceMs)
        {
            return OperationResult.Failure($"timeoutMs must be between 1 and {MaxCloseGraceMs}.");
        }
        // The owner is read again here: a handle can be reused after the first check.
        if (WindowHandleCheck.Refusal(windowHandle, processId, _environment.WindowOwner(windowHandle)) is { } refused)
        {
            return refused;
        }

        int error = _environment.PostClose(windowHandle);
        if (error != 0)
        {
            return error == AccessDeniedError
                ? OperationResult.FailureWith(
                    $"Access denied closing window {windowHandle}: it probably runs with higher privileges than Winsight.",
                    new { code = AccessDeniedCode, processId, windowHandle })
                : OperationResult.FailureWith(
                    $"Could not close window {windowHandle} (Win32 error {error}).",
                    new { code = CloseFailedCode, processId, windowHandle });
        }

        long startMs = _environment.ElapsedMs();
        while (_environment.WindowOwner(windowHandle) == processId)
        {
            if (_environment.ElapsedMs() - startMs >= timeoutMs)
            {
                return OperationResult.FailureWith(
                    $"Window {windowHandle} of process {processId} is still open. Complete any close/save " +
                    "confirmation (see data.blockingWindows).",
                    new
                    {
                        code = StillOpenCode,
                        processId,
                        windowHandle,
                        blockingWindows = BlockingWindows(processId, windowHandle),
                    });
            }
            _environment.Sleep(CloseSliceMs);
        }

        // The exit comes first: an application may hide its window and then finish shutting down.
        bool processExited = HasExitedAfterClose(processId);
        bool? hidden = !processExited && IsHidden(windowHandle) ? true : null;
        return OperationResult.OkWith(
            new WindowClosedResult(processId, windowHandle, Closed: true, processExited, hidden));
    }

    // On a shared host the other windows belong to other applications: only the asked one and what it owns.
    private object[] BlockingWindows(int processId, long windowHandle)
    {
        IReadOnlyList<WindowDescriptor> windows = _environment.ListWindows(processId);
        if (!windows.Any(w => IsFrameHost(w) ||
                string.Equals(w.ProcessName, ShellProcessName, StringComparison.OrdinalIgnoreCase)))
        {
            return Blocking(windows);
        }
        HashSet<long> own = [windowHandle];
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (WindowDescriptor window in windows.Where(w => own.Contains(w.OwnerHandle)))
            {
                grew |= own.Add(window.WindowHandle);
            }
        }
        return Blocking(windows.Where(w => own.Contains(w.WindowHandle)));
    }

    // A window being destroyed is hidden first: one more look tells the two apart.
    private bool IsHidden(long windowHandle)
    {
        if (!_environment.WindowExists(windowHandle))
        {
            return false;
        }
        _environment.Sleep(CloseSliceMs);
        return _environment.WindowExists(windowHandle) && _environment.WindowOwner(windowHandle) is null;
    }

    // A process whose last window closed takes a moment to end.
    private bool HasExitedAfterClose(int processId)
    {
        using ICloseableProcess? process = _environment.FindProcess(processId);
        if (process is null)
        {
            return true;
        }
        try
        {
            return _environment.ListWindows(processId).Count == 0
                ? WaitForExit(process, ExitSettleMs)
                : process.HasExited;
        }
        catch (Exception ex) when (
            ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return HasExitedOrGone(process, processId);
        }
    }
}
