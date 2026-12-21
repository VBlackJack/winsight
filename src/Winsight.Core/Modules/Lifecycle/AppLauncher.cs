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
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Modules.Lifecycle;

internal interface ILaunchedProcess : IDisposable
{
    int Id { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    void Refresh();
}

internal interface ILaunchEnvironment
{
    bool FileExists(string path);
    ILaunchedProcess Start(ProcessStartInfo startInfo);
    IReadOnlyList<WindowDescriptor> ListWindows(int? processId);
    string? AliasPackageFamily(string path);
    string? ProcessPackageFamily(int processId);
    long ElapsedMs();
    void Sleep(int milliseconds);
}

/// <summary>
/// Launches and tears down applications under test. Launch waits until the
/// target's window is actually present before returning, so the agent never
/// races a still-initializing UI: the returned <see cref="LaunchResult"/>
/// carries a classified window descriptor ready to drive.
/// </summary>
public sealed class AppLauncher
{
    public const int DefaultLaunchTimeoutMs = 15_000;
    internal const int MaxLaunchTimeoutMs = 120_000;
    internal const int DefaultCloseGraceMs = 5_000;
    private const int WindowPollIntervalMs = 150;
    private const int MaxHandoffCandidates = 10;
    private const string HandoffUnconfirmedCode = "handoff_unconfirmed";
    private const string ExecutableNotFoundCode = "executable_not_found";
    private const string StartFailedCode = "start_failed";
    private const string ExitedDuringStartupCode = "exited_during_startup";
    private const string WindowTimeoutCode = "window_timeout";

    private readonly ILaunchEnvironment _environment;

    public AppLauncher(WindowDiscovery discovery)
        : this(new NativeLaunchEnvironment(discovery))
    {
    }

    internal AppLauncher(ILaunchEnvironment environment)
    {
        _environment = environment;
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
        int timeoutMs = DefaultLaunchTimeoutMs)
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

        ILaunchedProcess startedProcess;
        try
        {
            startedProcess = _environment.Start(startInfo);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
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
                        HandedOffToProcessId: handedOff.ProcessId));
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
    /// (CloseMainWindow) and reports a still-running process if it does not exit
    /// within the grace window; only <paramref name="force"/> permits killing.
    /// </summary>
    public OperationResult Close(int processId, bool force = false)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            // No such process: the desired end state (gone) already holds.
            return OperationResult.OkWith(new { processId, alreadyExited = true });
        }

        using (process)
        {
            if (force)
            {
                process.Kill(entireProcessTree: true);
                if (!process.WaitForExit(DefaultCloseGraceMs))
                {
                    return OperationResult.FailureWith(
                        $"Process {processId} has not exited after the forced termination request.",
                        new { processId, stillRunning = true, forced = true });
                }
                return OperationResult.OkWith(new { processId, forced = true });
            }

            bool requested = process.CloseMainWindow();
            if (requested && process.WaitForExit(DefaultCloseGraceMs))
            {
                return OperationResult.OkWith(new { processId, forced = false });
            }

            return OperationResult.FailureWith(
                $"Process {processId} is still running. Complete any close/save confirmation, " +
                "or explicitly request force=true to terminate it.",
                new { processId, stillRunning = true, closeRequested = requested, forced = false });
        }
    }

    private WindowDescriptor? PickWindow(int processId, string? waitForWindowTitle)
    {
        IReadOnlyList<WindowDescriptor> windows = _environment.ListWindows(processId);
        if (waitForWindowTitle is not null)
        {
            return windows.FirstOrDefault(
                w => w.Title.Contains(waitForWindowTitle, StringComparison.OrdinalIgnoreCase));
        }

        return windows.FirstOrDefault(w => w.Kind == WindowClassifier.KindMain)
            ?? windows.FirstOrDefault(w => !string.IsNullOrEmpty(w.Title));
    }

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
            : appeared.FirstOrDefault(
                w => w.Title.Contains(expectedExeName, StringComparison.OrdinalIgnoreCase));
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

    private sealed class NativeLaunchEnvironment(WindowDiscovery discovery) : ILaunchEnvironment
    {
        public bool FileExists(string path) => File.Exists(path);

        public ILaunchedProcess Start(ProcessStartInfo startInfo)
        {
            Process started = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Process.Start returned null.");
            return new NativeLaunchedProcess(started);
        }

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) => discovery.List(processId);

        public string? AliasPackageFamily(string path) => PackageIdentity.FromAlias(path);

        public string? ProcessPackageFamily(int processId) => PackageIdentity.FromProcess(processId);

        public long ElapsedMs() => Environment.TickCount64;

        public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);
    }
}
