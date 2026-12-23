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

namespace Winsight.Core.Modules.Lifecycle;

public sealed partial class AppLauncher
{
    private const string CatalogUnavailableCode = "app_catalog_unavailable";
    private const string CoreWindowClass = "Windows.UI.Core.CoreWindow";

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
        return ApplicationMatcher.Resolve(applications, request, listable);
    }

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

        int activated;
        try
        {
            activated = _environment.ActivateApplication(application.AppId, arguments);
        }
        catch (Exception ex) when (IsShellFailure(ex))
        {
            return OperationResult.FailureWith(
                $"Failed to activate \"{application.AppId}\": {ex.Message}", new { code = StartFailedCode });
        }

        long startMs = _environment.ElapsedMs();
        WindowDescriptor? window = null;
        WindowDescriptor? bare = null;
        while (window is null && _environment.ElapsedMs() - startMs <= timeoutMs)
        {
            (window, bare) = PickActivatedWindow(activated, application.PackageFamily, waitForWindowTitle);
            if (window is null)
            {
                _environment.Sleep(WindowPollIntervalMs);
            }
        }

        // A core window with no frame is taken only once no frame has shown up.
        window ??= bare;
        if (window is null)
        {
            return OperationResult.FailureWith(
                $"Process {activated} was activated but its window did not appear within {timeoutMs} ms.",
                new { code = WindowTimeoutCode, processId = activated, stillRunning = true, retryable = false });
        }

        return OperationResult.OkWith(new LaunchResult(
            window.ProcessId,
            window,
            AppProcessId: window.ProcessId == activated ? null : activated));
    }

    // The shell reports its failures as several exception types, depending on the HRESULT.
    private static bool IsShellFailure(Exception ex) =>
        ex is COMException or TimeoutException or UnauthorizedAccessException or IOException
            or ArgumentException or InvalidCastException;

    private (WindowDescriptor? Window, WindowDescriptor? Bare) PickActivatedWindow(
        int activated, string? packageFamily, string? waitForWindowTitle)
    {
        List<WindowDescriptor> windows = _environment
            .ListWindows(processId: null)
            .Where(w => waitForWindowTitle is null ||
                        w.Title.Contains(waitForWindowTitle, StringComparison.OrdinalIgnoreCase))
            .ToList();

        WindowDescriptor? frame = windows.FirstOrDefault(w =>
            string.Equals(w.ProcessName, FrameHostProcesses.HostProcessName, StringComparison.OrdinalIgnoreCase) &&
            _environment.HostedByWindow(w.WindowHandle).Contains(activated));
        if (frame is not null)
        {
            return (frame, null);
        }

        WindowDescriptor[] own =
        [
            .. windows.Where(w => w.ProcessId == activated),
            .. windows.Where(w => w.ProcessId != activated && packageFamily is not null && string.Equals(
                _environment.ProcessPackageFamily(w.ProcessId), packageFamily, StringComparison.OrdinalIgnoreCase)),
        ];
        return (
            own.FirstOrDefault(w => w.ClassName != CoreWindowClass),
            own.FirstOrDefault(w => w.ClassName == CoreWindowClass));
    }
}
