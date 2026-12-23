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
using Winsight.Core.Modules.Lifecycle;

namespace Winsight.Core.Tests;

/// <summary>Stands in for the desktop: windows, processes, activation and window closing.</summary>
internal sealed class ApplicationDesktop : ILaunchEnvironment, ICloseableProcess
{
    public const int Pid = 4242;

    private long _elapsedMs;

    public List<WindowDescriptor> Windows { get; } = [];
    public Dictionary<long, int[]> Framed { get; } = [];
    public Dictionary<int, string> Families { get; } = [];
    public HashSet<long> Open { get; } = [];
    public List<long> Posted { get; } = [];
    public List<(string AppId, string? Arguments)> Activations { get; } = [];
    public ProcessStartInfo? Started { get; private set; }
    public int PostError { get; init; }
    public bool ClosesWindows { get; init; } = true;
    public bool ExitsAfterLastWindow { get; init; }
    public bool Exited { get; init; }
    public Exception? ActivationFault { get; init; }
    public Dictionary<int, string> AppIds { get; } = [];
    public Dictionary<int, DateTime> StartTimes { get; } = [];
    public HashSet<long> Invisible { get; } = [];
    public bool HidesWindows { get; init; }
    public bool StarterExits { get; init; }
    public int? ActivatedExitCode { get; init; } = 0;
    public int OpenedHandles { get; private set; }
    public int DisposedHandles { get; private set; }
    public DateTime Now { get; init; } = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    public Action? Starting { get; set; }
    public Action? Sleeping { get; set; }

    public static WindowDescriptor Window(
        int processId, long handle, string name = "app", string className = "Window", string title = "Title") =>
        new(processId, handle, title, name, false, 0, 0, 800, 600, "main", className);

    public WindowDescriptor Add(WindowDescriptor window)
    {
        Windows.Add(window);
        Open.Add(window.WindowHandle);
        return window;
    }

    public int ActivateApplication(string appId, string? arguments)
    {
        Activations.Add((appId, arguments));
        return ActivationFault is null ? Pid : throw ActivationFault;
    }

    public ILaunchedProcess Start(ProcessStartInfo startInfo)
    {
        Started = startInfo;
        Starting?.Invoke();
        return new Running(StarterExits);
    }

    public ILaunchedProcess? OpenActivated(int processId)
    {
        OpenedHandles++;
        return new Activated(this);
    }

    public string? ProcessAppUserModelId(int processId) => AppIds.GetValueOrDefault(processId);

    public DateTime? ProcessStartTimeUtc(int processId) =>
        StartTimes.TryGetValue(processId, out DateTime started) ? started : null;

    public DateTime UtcNow() => Now;

    public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) =>
        Windows.Where(w => (processId is null ? w.Title.Length > 0 : w.ProcessId == processId) &&
                           Open.Contains(w.WindowHandle) && !Invisible.Contains(w.WindowHandle)).ToList();

    public IReadOnlyList<int> HostedByWindow(long windowHandle) =>
        Framed.TryGetValue(windowHandle, out int[]? hosted) ? hosted : [];

    public string? ProcessPackageFamily(int processId) => Families.GetValueOrDefault(processId);

    public int? WindowOwner(long windowHandle) =>
        Open.Contains(windowHandle) && !Invisible.Contains(windowHandle)
            ? Windows.First(w => w.WindowHandle == windowHandle).ProcessId
            : null;

    public bool WindowExists(long windowHandle) => Open.Contains(windowHandle);

    public int PostClose(long windowHandle)
    {
        Posted.Add(windowHandle);
        if (PostError == 0 && HidesWindows)
        {
            Invisible.Add(windowHandle);
        }
        else if (PostError == 0 && ClosesWindows)
        {
            Open.Remove(windowHandle);
        }
        return PostError;
    }

    public ICloseableProcess? FindProcess(int processId) => this;

    public bool HasExited => Exited || (ExitsAfterLastWindow && ListWindows(Pid).Count == 0);

    public bool CloseMainWindow() => false;

    public bool WaitForExit(int milliseconds)
    {
        _elapsedMs += milliseconds;
        return HasExited;
    }

    public void KillTree() => throw new InvalidOperationException("Closing a window must never kill.");

    public void Dispose()
    {
    }

    public bool FileExists(string path) => true;

    public string? AliasPackageFamily(string path) => null;

    public long ElapsedMs() => _elapsedMs;

    public void Sleep(int milliseconds)
    {
        _elapsedMs += milliseconds;
        Sleeping?.Invoke();
    }

    private sealed class Activated(ApplicationDesktop desktop) : ILaunchedProcess
    {
        public int Id => Pid;
        public bool HasExited => desktop.Exited;
        public int ExitCode => desktop.ActivatedExitCode ?? throw new InvalidOperationException("Unreadable.");

        public void Refresh()
        {
        }

        public void Dispose() => desktop.DisposedHandles++;
    }

    private sealed class Running(bool exited) : ILaunchedProcess
    {
        public int Id => Pid;
        public bool HasExited => exited;
        public int ExitCode => 0;

        public void Refresh()
        {
        }

        public void Dispose()
        {
        }
    }
}
