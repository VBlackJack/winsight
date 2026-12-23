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
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.Processes;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

[McpServerToolType]
public static class LifecycleTool
{
    private const string LaunchAction = "launch_app";
    private const string CloseAction = "close_app";
    private const string NotLaunchableCode = "app_not_launchable";
    private const string EnvironmentUnsupportedCode = "environment_unsupported";
    private const string ReusedProcessWarning =
        "The application was already running and may not have received the environment variables. " +
        "Close it and launch again to be sure.";
    private const string PackagedCloseSentence =
        "A packaged application shows in a shared host process: close it with close_app() right after " +
        "launch_app, or with close_app(windowHandle).";

    [McpServerTool(Name = "launch_app", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Start an application and wait until its window is actually present before returning, " +
                 "so you never race a still-initializing UI. Give `path` for an executable, or `app` for an " +
                 "installed application by name. Automatically binds the launched process as the " +
                 "session target unless setAsTarget=false, so follow-up tools need no set_target call. " +
                 "targetSet=false with targetError means the target was refused and none is set. " +
                 "Returns an OperationResult whose data carries the new processId and a classified window " +
                 "descriptor (kind, bounds, etc.) ready to drive, with no follow-up list_windows/poll needed. " +
                 "When a stub launcher or app execution alias exits with code 0 and hands off to another " +
                 "process (for example Windows 11 Notepad), binds to a new window matching the title, executable " +
                 "name or package and reports handedOffToProcessId. A handoff_unconfirmed failure means the app " +
                 "was started but not identified: use set_target on one of data.candidates, do not relaunch. " +
                 "alias names the new target for switch_target. " +
                 PackagedCloseSentence)]
    public static string LaunchApp(
        AppLauncher launcher,
        SessionTarget target,
        ApplicationProfiles profiles,
        [Description("Absolute path to the executable to launch. Give path or app, not both.")]
        string? path = null,
        [Description("Optional command-line arguments passed to the process.")]
        string? arguments = null,
        [Description("Optional working directory. Defaults to the executable's own directory.")]
        string? workingDirectory = null,
        [Description("Optional case-insensitive substring of the window title to wait for. " +
                     "When omitted, the launcher waits for the process's main window.")]
        string? waitForWindowTitle = null,
        [Description("Max milliseconds to wait for the window. Default 15000; max 120000.")]
        int timeoutMs = AppLauncher.DefaultLaunchTimeoutMs,
        [Description("Automatically set the launched processId as the session default target (default true).")]
        bool setAsTarget = true,
        [Description("Installed application: exact appId, display name, or executable name of an entry " +
                     "without arguments. A failure lists candidates.")]
        string? app = null,
        [Description("Environment variables added over the inherited ones; a null value removes one. " +
                     "Results report names only.")]
        Dictionary<string, string?>? environment = null,
        [Description("Optional short alias (1..32 ASCII letters/digits/_/-) to come back to this target " +
                     "with switch_target. Needs setAsTarget.")]
        string? alias = null)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            if (environment is not null && LaunchVariables.Validate(environment) is { } invalid)
            {
                return Serialize(InvalidArguments(invalid));
            }
            if ((path is null) == (app is null) || (app is not null && string.IsNullOrWhiteSpace(app)))
            {
                return Serialize(InvalidArguments("Give exactly one of path or app."));
            }
            if (alias is not null && (!setAsTarget || !SessionTarget.IsValidAlias(alias)))
            {
                return Serialize(InvalidArguments(
                    setAsTarget ? SessionTarget.AliasRule : "alias needs setAsTarget=true."));
            }

            InstalledApplication? installed = null;
            if (app is not null)
            {
                ApplicationResolution resolution = launcher.ResolveApplication(
                    app, entry => IsListable(launcher, entry));
                if (resolution.Match is not { } match)
                {
                    return Serialize(resolution.Failure!);
                }
                installed = match;
            }
            if (Refusal(launcher, installed, path, environment) is { } refused)
            {
                return Serialize(refused);
            }

            string? executable = installed is null ? path : installed.Executable;
            string? commandLine = JoinArguments(installed?.Arguments, arguments);
            IReadOnlyList<string>? environmentNames = LaunchVariables.Names(environment);
            object preview = installed is null
                ? new { path, arguments, workingDirectory, environmentNames }
                : new
                {
                    app,
                    name = installed.Name,
                    appId = installed.AppId,
                    executable,
                    arguments = commandLine,
                    workingDirectory,
                    environmentNames,
                };
            if (ToolAccessPolicy.GuardMutation(LaunchAction, preview) is { } gated)
            {
                return Serialize(gated);
            }

            OperationResult result = executable is null
                ? launcher.Activate(installed!, commandLine, waitForWindowTitle, timeoutMs)
                : launcher.Launch(
                    executable, commandLine, workingDirectory, waitForWindowTitle, timeoutMs, environment);
            if (result.Success && result.Data is LaunchResult launched)
            {
                result = Bind(
                    launched with
                    {
                        EnvironmentNames = environmentNames,
                        Application = installed?.Summary(),
                        Warning = launched.ReusedRunningProcess == true && environment is { Count: > 0 }
                            ? ReusedProcessWarning
                            : null,
                    },
                    target,
                    profiles,
                    setAsTarget,
                    byName: installed is not null,
                    alias);
            }
            return Serialize(result);
        });
    }

    [McpServerTool(Name = "close_app", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Close a process by id. By default requests a graceful shutdown (CloseMainWindow) and " +
                 "fails with still_running and the process's blockingWindows (modal first) if it does not " +
                 "exit within timeoutMs; set force=true to kill the process tree immediately. " +
                 "access_denied means the process is out of reach (usually elevated). A process that is " +
                 "already gone is reported as success. With windowHandle, closes that one window only and " +
                 "fails with still_open if it stays. hidden=true means that the application still runs " +
                 "without that window. " + PackagedCloseSentence)]
    public static string CloseApp(
        AppLauncher launcher,
        SessionTarget target,
        [Description("Kill the process tree immediately instead of requesting a graceful close.")]
        bool force = false,
        [Description("Process id to close (from launch_app or list_windows). Optional; falls back to the session default set by set_target.")]
        int? processId = null,
        [Description("Milliseconds to wait for a graceful close. Default 5000; 1 to 30000.")]
        int timeoutMs = AppLauncher.DefaultCloseGraceMs,
        [Description("Close only this top-level window of the process (from list_windows). Not with force.")]
        long? windowHandle = null,
        SessionMemory? memory = null)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            if (force && windowHandle is not null)
            {
                return Serialize(InvalidArguments("force=true kills a whole process: it cannot take windowHandle."));
            }
            if (!WindowTargetResolver.TryResolve(
                    target, processId, windowHandle, launcher.WindowProcessId, out int pid, out OperationResult? refused))
            {
                return Serialize(refused!);
            }
            // On a shared host only a window is closed: the one kept with the target when none is named.
            TargetEntry? bound = windowHandle is null && target.Current is { } current && current.ProcessId == pid
                ? current
                : null;
            long? kept = bound?.WindowHandle;
            if (windowHandle is null && (force || kept is null) &&
                ToolAccessPolicy.SharedHostRefusal(pid) is { } shared)
            {
                return Serialize(AgentFailure.Repairable(
                    ToolAccessPolicy.SharedHostCode, shared, suggestedTool: CloseAction,
                    suggestedArgs: kept is null ? null : new { processId = pid, windowHandle = kept },
                    retryable: false));
            }
            if (!force)
            {
                windowHandle ??= kept;
            }
            if (force && ToolAccessPolicy.DeniedDescendantRefusal(pid) is { } denied)
            {
                return Serialize(AgentFailure.TargetRefused(denied));
            }
            // A handle that is no window of the process any more is answered by the close itself.
            if (windowHandle is { } frame && launcher.WindowProcessId(frame) == pid &&
                ToolAccessPolicy.FrameCloseRefusal(pid, frame) is { } content)
            {
                return Serialize(content);
            }
            if (ToolAccessPolicy.GuardMutation(
                    CloseAction, new { processId = pid, force, timeoutMs, windowHandle }) is { } gated)
            {
                return Serialize(gated);
            }
            // The kept window may have been closed, or its handle given to another application.
            if (!force && kept is { } launched &&
                (launcher.WindowProcessId(launched) != pid || !bound!.Shows(pid, launched)))
            {
                if (ToolAccessPolicy.ReadProcessName(pid).Running)
                {
                    target.ClearDefaultWindow(launched);
                    return Serialize(OperationResult.OkWith(
                        new { processId = pid, windowHandle = launched, alreadyClosed = true }));
                }
                // The host itself ended: the process close answers that.
                windowHandle = null;
            }
            OperationResult result = windowHandle is { } handle
                ? launcher.CloseWindow(pid, handle, timeoutMs)
                : launcher.Close(pid, force, timeoutMs);
            // A closed window leaves its process running unless it was the last one.
            if (result.Success && result.Data is not WindowClosedResult { ProcessExited: false })
            {
                target.Forget(pid);
                memory?.Forget(pid);
            }
            else if (result.Success && windowHandle is { } closed)
            {
                target.ClearDefaultWindow(closed);
            }
            return Serialize(result);
        });
    }

    // Candidates of a failed lookup: only entries a launch would accept.
    private static bool IsListable(AppLauncher launcher, InstalledApplication application) =>
        application switch
        {
            { Executable: { } executable } =>
                ToolAccessPolicy.TryAuthorizeLaunch(executable, out _) &&
                ToolAccessPolicy.TryAuthorizeEntryArguments(application.Arguments, out _),
            { IsPackaged: true } => ToolAccessPolicy.TryAuthorizePackagedLaunch(
                application.AppId, () => launcher.PackagedExecutableName(application), out _),
            _ => false,
        };

    // Authorized before the dry-run gate, so a preview never shows a launch the real call would refuse.
    private static OperationResult? Refusal(
        AppLauncher launcher,
        InstalledApplication? installed, string? path, IReadOnlyDictionary<string, string?>? environment)
    {
        if (installed is { Executable: null, IsPackaged: false })
        {
            return OperationResult.FailureWith(
                $"\"{installed.Name}\" does not start a program: its target is a document, a console or an address.",
                new { code = NotLaunchableCode, name = installed.Name, appId = installed.AppId });
        }

        string? executable = installed is null ? path : installed.Executable;
        string error;
        bool allowed = executable is null
            ? ToolAccessPolicy.TryAuthorizePackagedLaunch(
                installed!.AppId, () => launcher.PackagedExecutableName(installed), out error)
            : ToolAccessPolicy.TryAuthorizeLaunch(executable, out error);
        if (!allowed ||
            !ToolAccessPolicy.TryAuthorizeEntryArguments(installed?.Arguments, out error) ||
            !ToolAccessPolicy.TryAuthorizeLaunchEnvironment(environment, out error))
        {
            return AgentFailure.TargetRefused(error);
        }

        return executable is null && environment is { Count: > 0 }
            ? OperationResult.FailureWith(
                $"\"{installed!.Name}\" is a packaged application: it cannot be given environment variables.",
                new { code = EnvironmentUnsupportedCode, appId = installed.AppId })
            : null;
    }

    private static OperationResult Bind(
        LaunchResult launched,
        SessionTarget target,
        ApplicationProfiles profiles,
        bool setAsTarget,
        bool byName,
        string? alias)
    {
        bool targetSet = false;
        string? targetError = null;
        bool framed = string.Equals(
            launched.Window.ProcessName, FrameHostProcesses.HostProcessName, StringComparison.OrdinalIgnoreCase);
        string? hint = framed
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"This application shares process {launched.ProcessId} with other packaged applications: pass " +
                $"windowTitle (or windowHandle where accepted) so that a call reaches the right window.")
            : null;
        if (setAsTarget)
        {
            long handle = launched.Window.WindowHandle;
            string refusal;
            targetSet = framed
                ? target.TrySetWindow(
                    launched.ProcessId, handle, ToolAccessPolicy.HostedInWindow(handle), alias, out refusal)
                : target.TrySet(launched.ProcessId, out refusal, alias);
            if (!targetSet)
            {
                // Keeping the old target would let the next call act on the wrong application.
                target.ClearDefault();
                if (alias is not null)
                {
                    target.Clear(alias);
                }
                targetError = $"{refusal} The previous session target was cleared.";
            }
        }

        // A refused process is content too: no window title, no profile lookup.
        bool readable = ToolAccessPolicy.TryAuthorizeProcess(launched.ProcessId, out _);
        if (!readable)
        {
            if (byName)
            {
                // Started by name, the window may be one that was already open: none of it is described.
                return OperationResult.OkWith(new
                {
                    processId = launched.ProcessId,
                    targetSet,
                    targetError,
                    appProcessId = launched.AppProcessId,
                    handedOffToProcessId = launched.HandedOffToProcessId,
                    environmentNames = launched.EnvironmentNames,
                    application = launched.Application,
                    reusedRunningProcess = launched.ReusedRunningProcess,
                    warning = launched.Warning,
                    hint,
                });
            }
            launched = launched with { Window = launched.Window with { Title = string.Empty } };
        }
        IReadOnlyList<string> matchingProfiles =
            readable ? profiles.FindMatchingNames(launched.ProcessId) : [];
        return OperationResult.OkWith(launched with
        {
            MatchingProfiles = matchingProfiles.Count > 0 ? matchingProfiles : null,
            TargetSet = targetSet,
            TargetError = targetError,
            Hint = hint,
        });
    }

    private static string? JoinArguments(string? entry, string? caller) =>
        string.IsNullOrEmpty(entry) ? caller
        : string.IsNullOrEmpty(caller) ? entry
        : $"{entry} {caller}";

    private static OperationResult InvalidArguments(string message) =>
        OperationResult.FailureWith(message, new { code = FailureClassifier.InvalidArgumentsCode });

    private static string Serialize(OperationResult result) =>
        JsonSerializer.Serialize(result, JsonOptions.Default);
}
