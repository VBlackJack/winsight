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
using Winsight.Core.Modules.Processes;
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Modules.Lifecycle;

public sealed partial class AppLauncher
{
    private const string CatalogUnavailableCode = "app_catalog_unavailable";
    private const string ActivationUnconfirmedCode = "activation_unconfirmed";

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
    /// Activate a packaged application and wait for its window: its own, one of its
    /// package, or the shared frame that shows it.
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

        long startMs = _environment.ElapsedMs();
        ActivationWindows found = default;
        bool gone = false;
        while (found.Own is null && !gone && _environment.ElapsedMs() - startMs <= timeoutMs)
        {
            found = PickActivatedWindow(activated, application.PackageFamily, waitForWindowTitle, baselineHandles);
            if (found.Own is null)
            {
                gone = HasGone(activated);
                if (!gone)
                {
                    _environment.Sleep(WindowPollIntervalMs);
                }
            }
        }

        // The process may have ended since the last poll: do not report it as still running.
        gone = gone || (found.Own is null && HasGone(activated));
        // An ended process handed over to an instance that was already open. A live one may
        // still be about to show its window, so its bare core window comes first.
        WindowDescriptor? window = found.Own ??
            (gone ? found.AlreadyOpen ?? found.Bare : found.Bare ?? found.AlreadyOpen);
        if (window is null)
        {
            return gone
                ? OperationResult.FailureWith(
                    $"Process {activated} exited during startup before a window appeared.",
                    new { code = ExitedDuringStartupCode, processId = activated })
                : OperationResult.FailureWith(
                    $"Process {activated} was activated but its window did not appear within {timeoutMs} ms.",
                    new { code = WindowTimeoutCode, processId = activated, stillRunning = !gone, retryable = false });
        }

        return OperationResult.OkWith(new LaunchResult(
            window.ProcessId,
            window,
            AppProcessId: window.ProcessId == activated ? null : activated));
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
        int activated, string? packageFamily, string? waitForWindowTitle, HashSet<long> baselineHandles)
    {
        List<WindowDescriptor> windows = _environment
            .ListWindows(processId: null)
            .Where(w => TitleMatches(w, waitForWindowTitle))
            .ToList();

        WindowDescriptor? frame = windows.FirstOrDefault(w =>
            string.Equals(w.ProcessName, FrameHostProcesses.HostProcessName, StringComparison.OrdinalIgnoreCase) &&
            _environment.HostedByWindow(w.WindowHandle).Contains(activated));
        if ((frame ?? PickWindow(activated, waitForWindowTitle, w => !IsCoreWindow(w))) is { } own)
        {
            return new ActivationWindows(own, null, null);
        }

        WindowDescriptor[] package =
        [
            .. windows
                .Where(w => w.ProcessId != activated && packageFamily is not null && string.Equals(
                    _environment.ProcessPackageFamily(w.ProcessId), packageFamily, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(w => w.Kind == WindowClassifier.KindMain),
        ];
        WindowDescriptor[] framed = [.. package.Where(w => !IsCoreWindow(w))];
        return new ActivationWindows(
            framed.FirstOrDefault(w => !baselineHandles.Contains(w.WindowHandle)),
            framed.FirstOrDefault(w => baselineHandles.Contains(w.WindowHandle)),
            _environment.ListWindows(activated).FirstOrDefault(
                w => IsCoreWindow(w) && TitleMatches(w, waitForWindowTitle))
            ?? package.FirstOrDefault(IsCoreWindow));
    }

    private static bool IsCoreWindow(WindowDescriptor window) =>
        window.ClassName == FrameHostProcesses.CoreWindowClass;

    private static bool TitleMatches(WindowDescriptor window, string? waitForWindowTitle) =>
        waitForWindowTitle is null || window.Title.Contains(waitForWindowTitle, StringComparison.OrdinalIgnoreCase);
}
