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
using System.Runtime.InteropServices;
using Winsight.Core.Models;
using Winsight.Core.Modules.Processes;
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Modules.Lifecycle;

public sealed partial class AppLauncher
{
    private const string CatalogUnavailableCode = "app_catalog_unavailable";
    private const string ActivationUnconfirmedCode = "activation_unconfirmed";

    // How long a new window is awaited, once the activated process has ended, when an older one is open.
    private const int HandOverGraceMs = 2_000;

    /// <summary>
    /// The installed application <paramref name="request"/> names. Entries that
    /// <paramref name="listable"/> rejects are never listed as candidates.
    /// </summary>
    public ApplicationResolution ResolveApplication(string request, Func<InstalledApplication, bool> listable)
    {
        IReadOnlyList<InstalledApplication> applications;
        try
        {
            applications = _catalog.List();
        }
        catch (Exception ex) when (IsShellFailure(ex))
        {
            return new ApplicationResolution(null, OperationResult.FailureWith(
                $"The installed applications cannot be read: {ex.Message} Call launch_app with path instead.",
                new { code = CatalogUnavailableCode }));
        }
        return ApplicationMatcher.Resolve(applications, request, listable, _catalog.PackagedExecutableName);
    }

    /// <summary>The file name of the program a packaged entry runs, or null when it cannot be read.</summary>
    public string? PackagedExecutableName(InstalledApplication application) =>
        _catalog.PackagedExecutableName(application);

    /// <summary>
    /// Activate a packaged application and wait for its window: its own, one of another
    /// of its processes, or the shared frame that shows it. A process that ends with code
    /// 0 has handed over: the wait goes on for a window of the process that took over.
    /// </summary>
    public OperationResult Activate(
        InstalledApplication application,
        string? arguments = null,
        string? waitForWindowTitle = null,
        int timeoutMs = DefaultLaunchTimeoutMs)
    {
        if (timeoutMs <= 0 || timeoutMs > MaxLaunchTimeoutMs)
        {
            return OperationResult.Failure($"timeoutMs must be between 1 and {MaxLaunchTimeoutMs}.");
        }

        HashSet<long> baselineHandles = _environment
            .ListWindows(processId: null)
            .Select(w => w.WindowHandle)
            .ToHashSet();

        DateTime startedAtUtc = _environment.UtcNow();
        int activated;
        try
        {
            activated = _environment.ActivateApplication(application.AppId, arguments);
        }
        catch (TimeoutException ex)
        {
            return ActivationUnconfirmed(application.AppId, ex);
        }
        catch (Exception ex) when (IsShellFailure(ex))
        {
            return OperationResult.FailureWith(
                $"Failed to activate \"{application.AppId}\": {ex.Message}", new { code = StartFailedCode });
        }

        using ILaunchedProcess? process = _environment.OpenActivated(activated);
        long startMs = _environment.ElapsedMs();
        long? endedAtMs = null;
        int? exitCode = null;
        ActivationWindows found;
        while (true)
        {
            if (endedAtMs is null && HasEnded(process, activated))
            {
                endedAtMs = _environment.ElapsedMs();
                exitCode = ReadExitCode(process);
                if (exitCode is { } crashed && crashed != 0)
                {
                    return ExitedDuringStartup(activated, crashed);
                }
            }

            found = PickActivatedWindow(activated, application, waitForWindowTitle, baselineHandles);
            long nowMs = _environment.ElapsedMs();
            bool handOverOver = found.AlreadyOpen is not null && nowMs - endedAtMs >= HandOverGraceMs;
            if (found.Own is not null || nowMs - startMs > timeoutMs || handOverOver)
            {
                break;
            }
            _environment.Sleep(WindowPollIntervalMs);
        }

        // A live process may still be about to show its window: one that was open before is not it.
        WindowDescriptor? window = found.Own ??
            (endedAtMs is null ? found.Bare : found.AlreadyOpen ?? found.Bare);
        if (window is null)
        {
            return endedAtMs is null
                ? ActivationTimeout(activated, application, baselineHandles, timeoutMs)
                : HandOverUnseen(activated, exitCode);
        }

        return OperationResult.OkWith(new LaunchResult(
            window.ProcessId,
            window,
            AppProcessId: window.ProcessId == activated ? null : activated,
            ReusedRunningProcess: StartedBefore(window, startedAtUtc)));
    }

    private OperationResult ActivationTimeout(
        int activated, InstalledApplication application, HashSet<long> baselineHandles, int timeoutMs)
    {
        object[] older = _environment
            .ListWindows(processId: null)
            .Where(w => w.ProcessId != activated && baselineHandles.Contains(w.WindowHandle) &&
                        IsOfApplication(w.ProcessId, application))
            .Take(MaxHandoffCandidates)
            .Select(w => (object)new { processId = w.ProcessId, windowHandle = w.WindowHandle })
            .ToArray();
        string note = older.Length == 0
            ? string.Empty
            : " The windows in data.candidates were open before the call: they were not taken for the new one.";
        return OperationResult.FailureWith(
            $"Process {activated} was activated but its window did not appear within {timeoutMs} ms.{note}",
            new
            {
                code = WindowTimeoutCode,
                processId = activated,
                stillRunning = true,
                retryable = false,
                candidates = older.Length == 0 ? null : older,
            });
    }

    // The process ended without crashing and no window followed: it may still be coming.
    private static OperationResult HandOverUnseen(int activated, int? exitCode)
    {
        string how = exitCode is null ? "(exit code unreadable)" : $"with code {exitCode}";
        return OperationResult.FailureWith(
            $"Process {activated} exited during startup {how} before a window appeared. The application may have " +
            "handed over to another process: check list_windows and do not call launch_app again at once.",
            new { code = ExitedDuringStartupCode, processId = activated, exitCode, retryable = false });
    }

    private bool HasEnded(ILaunchedProcess? process, int processId)
    {
        if (process is null)
        {
            return HasGone(processId);
        }
        try
        {
            process.Refresh();
            return process.HasExited;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return HasGone(processId);
        }
    }

    private static int? ReadExitCode(ILaunchedProcess? process)
    {
        try
        {
            return process?.ExitCode;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    // The activation call is still running: the application may start after this answer.
    private static OperationResult ActivationUnconfirmed(string appId, TimeoutException ex) =>
        OperationResult.FailureWith(
            $"Activation of \"{appId}\" was not confirmed: {ex.Message} The application may still start: do not " +
            "call launch_app again at once, check with list_windows.",
            new { code = ActivationUnconfirmedCode, retryable = false });

    // The shell reports its failures as several exception types, depending on the HRESULT.
    private static bool IsShellFailure(Exception ex) =>
        ex is COMException or TimeoutException or UnauthorizedAccessException or IOException
            or ArgumentException or InvalidCastException;

    private bool HasGone(int processId)
    {
        using ICloseableProcess? process = _environment.FindProcess(processId);
        return process is null || HasExitedOrGone(process, processId);
    }

    // Own shows the activation; the two others are only fallbacks.
    private readonly record struct ActivationWindows(
        WindowDescriptor? Own, WindowDescriptor? AlreadyOpen, WindowDescriptor? Bare);

    private ActivationWindows PickActivatedWindow(
        int activated, InstalledApplication application, string? waitForWindowTitle, HashSet<long> baselineHandles)
    {
        List<WindowDescriptor> windows = _environment
            .ListWindows(processId: null)
            .Where(w => TitleMatches(w, waitForWindowTitle))
            .ToList();

        WindowDescriptor? frame = windows.FirstOrDefault(
            w => IsFrameHost(w) && _environment.HostedByWindow(w.WindowHandle).Contains(activated));
        if ((frame ?? PickWindow(activated, waitForWindowTitle, w => !IsCoreWindow(w))) is { } own)
        {
            return new ActivationWindows(own, null, null);
        }

        WindowDescriptor[] others =
        [
            .. windows
                .Where(w => w.ProcessId != activated && IsOfApplication(w.ProcessId, application))
                .OrderByDescending(w => w.Kind == WindowClassifier.KindMain),
        ];
        WindowDescriptor[] framed = [.. others.Where(w => !IsCoreWindow(w))];
        return new ActivationWindows(
            framed.FirstOrDefault(w => !baselineHandles.Contains(w.WindowHandle)),
            framed.FirstOrDefault(w => baselineHandles.Contains(w.WindowHandle)),
            _environment.ListWindows(activated).FirstOrDefault(
                w => IsCoreWindow(w) && TitleMatches(w, waitForWindowTitle))
            ?? others.FirstOrDefault(w => IsCoreWindow(w) && !baselineHandles.Contains(w.WindowHandle)));
    }

    // A package can hold several applications: the family only speaks for a process with no application id.
    private bool IsOfApplication(int processId, InstalledApplication application) =>
        _environment.ProcessAppUserModelId(processId) is { } appId
            ? string.Equals(appId, application.AppId, StringComparison.OrdinalIgnoreCase)
            : application.PackageFamily is not null && string.Equals(
                _environment.ProcessPackageFamily(processId),
                application.PackageFamily,
                StringComparison.OrdinalIgnoreCase);

    private static bool IsCoreWindow(WindowDescriptor window) =>
        window.ClassName == FrameHostProcesses.CoreWindowClass;

    private static bool TitleMatches(WindowDescriptor window, string? waitForWindowTitle) =>
        waitForWindowTitle is null || window.Title.Contains(waitForWindowTitle, StringComparison.OrdinalIgnoreCase);
}
