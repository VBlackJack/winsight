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
using Winsight.Core.Models;
using Winsight.Core.Modules.Processes;
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Modules.Lifecycle;

internal interface ILaunchedProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    void Refresh();
}

internal interface ICloseableProcess : IDisposable
{
    bool HasExited { get; }
    bool CloseMainWindow();
    bool WaitForExit(int milliseconds);
    void KillTree();
}

internal interface ILaunchEnvironment
{
    ICloseableProcess? FindProcess(int processId);
    bool FileExists(string path);
    ILaunchedProcess Start(ProcessStartInfo startInfo);
    IReadOnlyList<WindowDescriptor> ListWindows(int? processId);
    string? AliasPackageFamily(string path);
    string? ProcessPackageFamily(int processId);
    int ActivateApplication(string appId, string? arguments);
    IReadOnlyList<int> HostedByWindow(long windowHandle);
    int? WindowOwner(long windowHandle);
    bool WindowExists(long windowHandle);
    int PostClose(long windowHandle);
    long ElapsedMs();
    void Sleep(int milliseconds);

    // The members below answer null when they cannot tell.

    /// <summary>A handle on the activated process, kept so that its exit code stays readable.</summary>
    ILaunchedProcess? OpenActivated(int processId) => null;

    string? ProcessAppUserModelId(int processId) => null;

    DateTime? ProcessStartTimeUtc(int processId) => null;

    DateTime UtcNow() => DateTime.UtcNow;
}

/// <summary>
/// Launches and tears down applications under test. Launch waits until the
/// target's window is actually present before returning, so the agent never
/// races a still-initializing UI: the returned <see cref="LaunchResult"/>
/// carries a classified window descriptor ready to drive.
/// </summary>
public sealed partial class AppLauncher
{
    public const int DefaultLaunchTimeoutMs = 15_000;
    internal const int MaxLaunchTimeoutMs = 120_000;
    public const int DefaultCloseGraceMs = 5_000;
    internal const int MaxCloseGraceMs = 30_000;
    private const int CloseSliceMs = 100;
    private const int AccessDeniedError = 5;
    private const string StillRunningCode = "still_running";
    private const string AccessDeniedCode = "access_denied";
    private const string CloseFailedCode = "close_failed";
    private const int WindowPollIntervalMs = 150;
    private const int MaxHandoffCandidates = 10;
    private const string HandoffUnconfirmedCode = "handoff_unconfirmed";
    private const string ExecutableNotFoundCode = "executable_not_found";
    private const string StartFailedCode = "start_failed";
    private const string ExitedDuringStartupCode = "exited_during_startup";
    private const string WindowTimeoutCode = "window_timeout";

    private readonly ILaunchEnvironment _environment;
    private readonly IApplicationCatalog _catalog;

    public AppLauncher(WindowDiscovery discovery)
        : this(new NativeLaunchEnvironment(discovery))
    {
    }

    internal AppLauncher(ILaunchEnvironment environment, IApplicationCatalog? catalog = null)
    {
        _environment = environment;
        _catalog = catalog ?? new ShellApplicationCatalog();
    }

    /// <summary>
    /// Start an executable and wait until its window appears. When
    /// <paramref name="waitForWindowTitle"/> is set, the launcher waits for a
    /// window whose title contains it; otherwise it waits for the process's main
    /// window. When a stub launcher or app execution alias exits with code 0
    /// before showing a window, waits for a newly created top-level window in
    /// another process that can be tied to the application (requested title,
    /// executable name, or the package of the execution alias) and binds to it,
    /// reporting <c>handedOffToProcessId</c>. Other new windows are only listed as
    /// candidates of a <c>handoff_unconfirmed</c> failure: any of them may be one
    /// the person at the desktop just opened.
    /// </summary>
    public OperationResult Launch(
        string path,
        string? arguments = null,
        string? workingDirectory = null,
        string? waitForWindowTitle = null,
        int timeoutMs = DefaultLaunchTimeoutMs,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return OperationResult.Failure("path is required.");
        }
        if (!_environment.FileExists(path))
        {
            return OperationResult.FailureWith(
                $"Executable not found: \"{path}\".", new { code = ExecutableNotFoundCode });
        }
        if (timeoutMs <= 0 || timeoutMs > MaxLaunchTimeoutMs)
        {
            return OperationResult.Failure(
                $"timeoutMs must be between 1 and {MaxLaunchTimeoutMs}.");
        }

        HashSet<long> baselineHandles = _environment
            .ListWindows(processId: null)
            .Select(w => w.WindowHandle)
            .ToHashSet();
        string expectedExeName = Path.GetFileNameWithoutExtension(path);

        ProcessStartInfo startInfo = new(path)
        {
            UseShellExecute = false,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Path.GetDirectoryName(path) ?? string.Empty
                : workingDirectory,
        };
        if (!string.IsNullOrEmpty(arguments))
        {
            startInfo.Arguments = arguments;
        }
        if (environment is { Count: > 0 })
        {
            LaunchVariables.Apply(startInfo.Environment, environment);
        }

        DateTime startedAtUtc = _environment.UtcNow();
        ILaunchedProcess startedProcess;
        try
        {
            startedProcess = _environment.Start(startInfo);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return OperationResult.FailureWith(
                $"Failed to start \"{path}\": {ex.Message}", new { code = StartFailedCode });
        }

        using ILaunchedProcess process = startedProcess;

        long startMs = _environment.ElapsedMs();
        bool exitedCleanly = false;
        string? aliasFamily = null;
        List<WindowDescriptor> appeared = [];
        while (_environment.ElapsedMs() - startMs <= timeoutMs)
        {
            if (!exitedCleanly)
            {
                process.Refresh();
                if (process.HasExited)
                {
                    if (process.ExitCode != 0)
                    {
                        return ExitedDuringStartup(process.Id, process.ExitCode);
                    }
                    exitedCleanly = true;
                    aliasFamily = _environment.AliasPackageFamily(path);
                }
            }

            if (!exitedCleanly)
            {
                WindowDescriptor? window = PickWindow(process.Id, waitForWindowTitle);
                if (window is not null)
                {
                    return OperationResult.OkWith(new LaunchResult(process.Id, window));
                }
            }
            else
            {
                appeared = ListAppearedWindows(baselineHandles, process.Id);
                WindowDescriptor? handedOff = PickHandedOffWindow(
                    appeared, waitForWindowTitle, expectedExeName, aliasFamily);
                if (handedOff is not null)
                {
                    return OperationResult.OkWith(new LaunchResult(
                        handedOff.ProcessId,
                        handedOff,
                        HandedOffToProcessId: handedOff.ProcessId,
                        ReusedRunningProcess: StartedBefore(handedOff, startedAtUtc)));
                }
            }

            _environment.Sleep(WindowPollIntervalMs);
        }

        // The process may have ended since the last poll: do not report it as still running.
        if (!exitedCleanly)
        {
            process.Refresh();
            if (process.HasExited)
            {
                if (process.ExitCode != 0)
                {
                    return ExitedDuringStartup(process.Id, process.ExitCode);
                }
                exitedCleanly = true;
            }
        }

        if (appeared.Count > 0)
        {
            return HandoffUnconfirmed(process.Id, appeared);
        }

        if (exitedCleanly)
        {
            return ExitedDuringStartup(process.Id, exitCode: 0);
        }

        string target = waitForWindowTitle is null
            ? "a main window"
            : $"a window whose title contains \"{waitForWindowTitle}\"";
        return OperationResult.FailureWith(
            $"Process {process.Id} started but {target} did not appear within {timeoutMs} ms. It is still running.",
            new { code = WindowTimeoutCode, processId = process.Id, stillRunning = true, retryable = false });
    }

    /// <summary>
    /// Close a process. By default this requests a graceful shutdown
    /// (CloseMainWindow) and reports a still-running process, with the windows
    /// that may be holding it, if it does not exit within the grace window; only
    /// <paramref name="force"/> permits killing.
    /// </summary>
    public OperationResult Close(int processId, bool force = false, int timeoutMs = DefaultCloseGraceMs)
    {
        if (timeoutMs <= 0 || timeoutMs > MaxCloseGraceMs)
        {
            return OperationResult.Failure($"timeoutMs must be between 1 and {MaxCloseGraceMs}.");
        }

        ICloseableProcess? found = _environment.FindProcess(processId);
        if (found is null)
        {
            // No such process: the desired end state (gone) already holds.
            return AlreadyExited(processId);
        }

        using ICloseableProcess process = found;
        try
        {
            return force ? Kill(process, processId) : CloseGracefully(process, processId, timeoutMs);
        }
        catch (Exception ex) when (
            ex is Win32Exception or InvalidOperationException or AggregateException or NotSupportedException)
        {
            return HasExitedOrGone(process, processId) ? AlreadyExited(processId) : CloseFault(processId, ex);
        }
    }

    private OperationResult Kill(ICloseableProcess process, int processId)
    {
        AggregateException? treeFault = null;
        try
        {
            process.KillTree();
        }
        catch (AggregateException ex)
        {
            // Some descendants refused to die: the root may still have been terminated.
            treeFault = ex;
        }

        if (!WaitForExit(process, DefaultCloseGraceMs))
        {
            return treeFault is not null
                ? CloseFault(processId, treeFault)
                : OperationResult.FailureWith(
                    $"Process {processId} has not exited after the forced termination request.",
                    new { code = StillRunningCode, processId, stillRunning = true, forced = true });
        }

        bool? treeIncomplete = treeFault is null ? null : true;
        return OperationResult.OkWith(new { processId, forced = true, treeIncomplete });
    }

    private OperationResult CloseGracefully(ICloseableProcess process, int processId, int timeoutMs)
    {
        bool requested = process.CloseMainWindow();
        if ((requested && WaitForExit(process, timeoutMs)) || process.HasExited)
        {
            return OperationResult.OkWith(new { processId, forced = false });
        }

        object[] blockingWindows = BlockingWindows(processId);
        return OperationResult.FailureWith(
            $"Process {processId} is still running. Complete any close/save confirmation " +
            "(see data.blockingWindows), or explicitly request force=true to terminate it.",
            new
            {
                code = StillRunningCode,
                processId,
                stillRunning = true,
                closeRequested = requested,
                forced = false,
                blockingWindows,
            });
    }

    // Titles are allowed here: these windows belong to the process being closed.
    private object[] BlockingWindows(int processId) => Blocking(_environment.ListWindows(processId));

    private static object[] Blocking(IEnumerable<WindowDescriptor> windows) => windows
        .OrderByDescending(w => w.IsModal)
        .Select(w => (object)new { windowHandle = w.WindowHandle, title = w.Title, kind = w.Kind, isModal = w.IsModal })
        .ToArray();

    // Short slices rather than one blocking wait, so the grace period follows the environment clock.
    private bool WaitForExit(ICloseableProcess process, int timeoutMs)
    {
        long startMs = _environment.ElapsedMs();
        for (long remaining = timeoutMs; remaining > 0; remaining = timeoutMs - (_environment.ElapsedMs() - startMs))
        {
            if (process.WaitForExit((int)Math.Min(remaining, CloseSliceMs)))
            {
                return true;
            }
        }
        return false;
    }

    private bool HasExitedOrGone(ICloseableProcess process, int processId)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // The handle cannot say (elevated or vanished process): ask whether the id still exists.
            using ICloseableProcess? again = _environment.FindProcess(processId);
            return again is null;
        }
    }

    private static OperationResult AlreadyExited(int processId) =>
        OperationResult.OkWith(new { processId, alreadyExited = true });

    private static OperationResult CloseFault(int processId, Exception fault) =>
        IsAccessDenied(fault)
            ? OperationResult.FailureWith(
                $"Access denied closing process {processId}: it probably runs with higher privileges than Winsight.",
                new { code = AccessDeniedCode, processId })
            : OperationResult.FailureWith(
                $"Could not close process {processId}: {fault.Message}",
                new { code = CloseFailedCode, processId });

    private static bool IsAccessDenied(Exception fault) => fault switch
    {
        Win32Exception win32 => win32.NativeErrorCode == AccessDeniedError,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsAccessDenied),
        _ => false,
    };

    private WindowDescriptor? PickWindow(
        int processId, string? waitForWindowTitle, Func<WindowDescriptor, bool>? eligible = null)
    {
        IEnumerable<WindowDescriptor> windows = _environment.ListWindows(processId);
        if (eligible is not null)
        {
            windows = windows.Where(eligible);
        }
        if (waitForWindowTitle is not null)
        {
            return windows.FirstOrDefault(
                w => w.Title.Contains(waitForWindowTitle, StringComparison.OrdinalIgnoreCase));
        }

        return windows.FirstOrDefault(w => w.Kind == WindowClassifier.KindMain)
            ?? windows.FirstOrDefault(w => !string.IsNullOrEmpty(w.Title));
    }

    // Null rather than false: an answer only says that a process was reused. A frame is judged
    // by the applications it shows: the shared host is usually older than any of them.
    private bool? StartedBefore(WindowDescriptor window, DateTime momentUtc)
    {
        IReadOnlyList<int> processes = IsFrameHost(window)
            ? _environment.HostedByWindow(window.WindowHandle)
            : [window.ProcessId];
        return processes.Any(id => _environment.ProcessStartTimeUtc(id) is { } started && started < momentUtc)
            ? true
            : null;
    }

    private static bool IsFrameHost(WindowDescriptor window) =>
        string.Equals(window.ProcessName, FrameHostProcesses.HostProcessName, StringComparison.OrdinalIgnoreCase);

    private List<WindowDescriptor> ListAppearedWindows(HashSet<long> baselineHandles, int exitedProcessId) =>
        _environment
            .ListWindows(processId: null)
            .Where(w => w.ProcessId != exitedProcessId && !baselineHandles.Contains(w.WindowHandle))
            .ToList();

    private WindowDescriptor? PickHandedOffWindow(
        IReadOnlyList<WindowDescriptor> appeared,
        string? waitForWindowTitle,
        string expectedExeName,
        string? aliasFamily)
    {
        if (waitForWindowTitle is not null)
        {
            return appeared.FirstOrDefault(
                w => w.Title.Contains(waitForWindowTitle, StringComparison.OrdinalIgnoreCase));
        }

        WindowDescriptor? byProcessName = appeared.FirstOrDefault(
            w => string.Equals(w.ProcessName, expectedExeName, StringComparison.OrdinalIgnoreCase));
        if (byProcessName is not null)
        {
            return byProcessName;
        }

        if (aliasFamily is not null)
        {
            WindowDescriptor? byPackage = appeared.FirstOrDefault(w => string.Equals(
                _environment.ProcessPackageFamily(w.ProcessId), aliasFamily, StringComparison.OrdinalIgnoreCase));
            if (byPackage is not null)
            {
                return byPackage;
            }
        }

        return string.IsNullOrWhiteSpace(expectedExeName)
            ? null
            : appeared.FirstOrDefault(w => HasWordStartingWith(w.Title, expectedExeName));
    }

    // A plain substring would let a short name such as "wt" match "Growth report".
    private static bool HasWordStartingWith(string title, string prefix)
    {
        for (int at = title.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
             at >= 0;
             at = title.IndexOf(prefix, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (at == 0 || !char.IsLetterOrDigit(title[at - 1]))
            {
                return true;
            }
        }
        return false;
    }

    private static OperationResult ExitedDuringStartup(int processId, int exitCode) =>
        OperationResult.FailureWith(
            $"Process {processId} exited during startup with code {exitCode} before a window appeared.",
            new { code = ExitedDuringStartupCode, processId, exitCode });

    // Titles are left out: these windows may have nothing to do with the launch.
    private static OperationResult HandoffUnconfirmed(int startedProcessId, IReadOnlyList<WindowDescriptor> appeared) =>
        OperationResult.FailureWith(
            $"Process {startedProcessId} exited with code 0 and none of the new windows could be confirmed as " +
            "the application. The application was started: calling launch_app again would start a second one. " +
            "Pick the right process from data.candidates with set_target.",
            new
            {
                code = HandoffUnconfirmedCode,
                launched = true,
                retryable = false,
                candidates = appeared
                    .Take(MaxHandoffCandidates)
                    .Select(w => new { processId = w.ProcessId, processName = w.ProcessName, windowHandle = w.WindowHandle })
                    .ToList(),
            });

    private sealed class NativeLaunchedProcess(Process process) : ILaunchedProcess
    {
        public int Id => process.Id;
        public bool HasExited => process.HasExited;
        public int ExitCode => process.ExitCode;
        public void Refresh() => process.Refresh();
        public void Dispose() => process.Dispose();
    }

    private sealed class NativeCloseableProcess(Process process) : ICloseableProcess
    {
        public bool HasExited => process.HasExited;
        public bool CloseMainWindow() => process.CloseMainWindow();
        public bool WaitForExit(int milliseconds) => process.WaitForExit(milliseconds);
        public void KillTree() => process.Kill(entireProcessTree: true);
        public void Dispose() => process.Dispose();
    }

    private sealed class NativeLaunchEnvironment(WindowDiscovery discovery) : ILaunchEnvironment
    {
        public ICloseableProcess? FindProcess(int processId)
        {
            try
            {
                return new NativeCloseableProcess(Process.GetProcessById(processId));
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        public bool FileExists(string path) => File.Exists(path);

        public ILaunchedProcess Start(ProcessStartInfo startInfo)
        {
            Process started = ProtocolSafeStart.Start(startInfo)
                ?? throw new InvalidOperationException("Process.Start returned null.");
            return new NativeLaunchedProcess(started);
        }

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) => discovery.List(processId);

        public string? AliasPackageFamily(string path) => PackageIdentity.FromAlias(path);

        public string? ProcessPackageFamily(int processId) => PackageIdentity.FromProcess(processId);

        public ILaunchedProcess? OpenActivated(int processId) => ActivatedProcess.Open(processId);

        public string? ProcessAppUserModelId(int processId) => PackageIdentity.AppUserModelId(processId);

        public DateTime? ProcessStartTimeUtc(int processId)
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

        public int ActivateApplication(string appId, string? arguments) =>
            PackagedActivation.Activate(appId, arguments);

        public IReadOnlyList<int> HostedByWindow(long windowHandle) => FrameHostProcesses.HostedIn(windowHandle);

        public int? WindowOwner(long windowHandle) => WindowHandleCheck.OwnerOf(windowHandle);

        public bool WindowExists(long windowHandle) => WindowHandleCheck.Exists(windowHandle);

        public int PostClose(long windowHandle) => WindowHandleCheck.PostClose(windowHandle);

        public long ElapsedMs() => Environment.TickCount64;

        public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);
    }
}
