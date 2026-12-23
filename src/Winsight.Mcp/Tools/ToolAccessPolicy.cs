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
using System.Text.RegularExpressions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.Processes;
using Winsight.Core.Modules.UserActivity;
using Winsight.Core.Modules.WebView2;

namespace Winsight.Mcp.Tools;

/// <summary>Whether a process runs, and its name when that can be read.</summary>
internal readonly record struct ProcessNameReading(bool Running, string? Name);

/// <summary>
/// The application showing a WebView2 process. <paramref name="Read"/> is false
/// when the process list could not be read; a null id means none is running.
/// </summary>
internal readonly record struct WebViewOwner(bool Read, int? ProcessId);

internal static partial class ToolAccessPolicy
{
    private static readonly char[] ListSeparators = { ';', ',' };

    private const string ExecutableSuffix = ".exe";
    private const string UnreadableName = "name unreadable";

    public const string AllowedProcessIdsVariable = "WINSIGHT_ALLOWED_PROCESS_IDS";
    public const string AllowedProcessNamesVariable = "WINSIGHT_ALLOWED_PROCESS_NAMES";
    public const string AllowedExecutablePathsVariable = "WINSIGHT_ALLOWED_EXECUTABLES";
    public const string DeniedProcessNamesVariable = "WINSIGHT_DENIED_PROCESS_NAMES";
    public const string AllowOwnHostVariable = "WINSIGHT_ALLOW_OWN_HOST";
    public const string DryRunVariable = "WINSIGHT_DRY_RUN";
    public const string PolicyDeniedCode = "policy_denied";
    public const string SharedHostCode = "shared_host_process";
    public const string FrameContentUnknownCode = "frame_content_unknown";

    // A raised packaged application needs a moment to be attached to its frame again.
    private const int FrameContentTimeoutMs = 1000;
    private const int FrameContentPollMs = 50;
    private const string FrameContentCause = "frame_content";

    public const string OwnHostProtectedCode = "own_host_protected";

    // Seams: tests set these to stand in for the running processes.
    internal static Func<int, ProcessNameReading> ReadProcessName { get; set; } = ReadRunningProcessName;

    // The stop switch is read with the session lock, ahead of it.
    internal static Func<SessionLockRefusal?> ReadSessionLock { get; set; } = UserActivityPolicy.EvaluateSessionLock;

    internal static Func<YieldRefusal?> ReadYield { get; set; } = UserActivityPolicy.EvaluateYield;

    internal static Func<int, IReadOnlyList<int>> HostedByFrame { get; set; } = FrameHostProcesses.Hosted;

    internal static Func<int, bool> IsOwnHost { get; set; } =
        processId => OwnHostProcesses.Current.IsProtected(processId);

    internal static Func<long, IReadOnlyList<int>> HostedInWindow { get; set; } = FrameHostProcesses.HostedIn;

    internal static Action<int> Wait { get; set; } = Thread.Sleep;

    internal static Func<long, string> WindowClassOf { get; set; } = FrameHostProcesses.ClassOf;

    internal static Func<int, WebViewOwner> ReadWebViewOwner { get; set; } = ReadRunningWebViewOwner;

    internal static Func<int, IReadOnlyList<int>?> ListDescendants { get; set; } = ProcessDescendants.TryList;

    /// <summary>The gates of a batch: each step's process, then the window a step brings forward.</summary>
    public static BatchGuard BatchGuard { get; } = new(StepRefusal, RaisedWindowRefusal);

    /// <summary>True when any list of allowed ids, allowed names or denied names is set.</summary>
    public static bool HasProcessLists =>
        IsListSet(AllowedProcessIdsVariable) ||
        IsListSet(AllowedProcessNamesVariable) ||
        IsListSet(DeniedProcessNamesVariable);

    /// <summary>True when input to the processes hosting this server is refused.</summary>
    public static bool IsOwnHostProtected => !IsOwnHostAllowed && OwnHostProcesses.Current.Any;

    private static bool IsOwnHostAllowed =>
        IsTruthy(Environment.GetEnvironmentVariable(AllowOwnHostVariable));

    public static bool IsDryRunEnabled =>
        IsTruthy(Environment.GetEnvironmentVariable(DryRunVariable));

    /// <summary>A WebView2 process is judged by its own name and by the application showing it.</summary>
    public static bool TryAuthorizeProcess(int processId, out string error) =>
        TryAuthorizeItself(processId, out error) &&
        (!HasProcessLists || TryAuthorizeShowingApplication(processId, out error));

    private static bool TryAuthorizeItself(int processId, out string error)
    {
        error = string.Empty;

        // The deny list comes first: it wins over both allow lists.
        if (DeniedNameOf(processId) is { } deniedName)
        {
            error = $"{PolicyDeniedCode}: Process {processId} ({deniedName}) is denied by {DeniedProcessNamesVariable}.";
            return false;
        }

        string[] allowedIds = SplitList(Environment.GetEnvironmentVariable(AllowedProcessIdsVariable));
        if (allowedIds.Length > 0 &&
            !allowedIds.Any(id => int.TryParse(id, out int allowed) && allowed == processId))
        {
            error = $"{PolicyDeniedCode}: Process {processId} is denied by {AllowedProcessIdsVariable}.";
            return false;
        }

        string[] allowedNames = SplitList(Environment.GetEnvironmentVariable(AllowedProcessNamesVariable));
        using Process? process = (allowedIds.Length > 0 || allowedNames.Length > 0)
            ? TryGetProcessById(processId)
            : null;
        if ((allowedIds.Length > 0 || allowedNames.Length > 0) && process is null)
        {
            error = $"Process {processId} is not running.";
            return false;
        }

        if (allowedNames.Length > 0)
        {
            string processName = process!.ProcessName;

            if (!allowedNames.Any(name => string.Equals(name, processName, StringComparison.OrdinalIgnoreCase)))
            {
                error = $"{PolicyDeniedCode}: Process {processId} ({processName}) is denied by {AllowedProcessNamesVariable}.";
                return false;
            }
        }

        return true;
    }

    private static bool TryAuthorizeShowingApplication(int processId, out string error)
    {
        error = string.Empty;
        if (!IsProcessNamed(processId, WebView2Detector.WebView2ProcessName))
        {
            return true;
        }
        WebViewOwner owner = ReadWebViewOwner(processId);
        if (!owner.Read && IsListSet(DeniedProcessNamesVariable))
        {
            error = $"{PolicyDeniedCode}: the application showing WebView2 process {processId} cannot be read " +
                    $"while {DeniedProcessNamesVariable} is set.";
            return false;
        }
        if (owner.ProcessId is not int shownBy || TryAuthorizeItself(shownBy, out string refusal))
        {
            return true;
        }
        error = $"{refusal} WebView2 process {processId} shows content of that application.";
        return false;
    }

    /// <summary>The gate of an action on a process: access to it, and it does not host this server.</summary>
    public static bool TryAuthorizeInput(int processId, out string error)
    {
        if (!TryAuthorizeProcess(processId, out error))
        {
            return false;
        }
        if (IsOwnHostAllowed || HostBehind(processId) is not int host)
        {
            return true;
        }

        string name = ReadProcessName(host).Name ?? UnreadableName;
        error = $"{OwnHostProtectedCode}: process {host} ({name}) hosts this server; input to it is blocked.";
        return false;
    }

    // The host of this server that input to this process would reach, or null.
    private static int? HostBehind(int processId)
    {
        if (IsOwnHost(processId))
        {
            return processId;
        }
        return IsProcessNamed(processId, WebView2Detector.WebView2ProcessName) &&
               ReadWebViewOwner(processId).ProcessId is int shownBy && IsOwnHost(shownBy)
            ? shownBy
            : null;
    }

    /// <summary>
    /// The second gate of a packaged application, asked once its frame was brought
    /// forward: a minimized one is detached from the frame until then. Null when the
    /// action may go on. Only a set deny list and the frame host cost a wait.
    /// </summary>
    public static OperationResult? RaisedWindowRefusal(int processId, long windowHandle)
    {
        if (!IsListSet(DeniedProcessNamesVariable) ||
            !IsProcessNamed(processId, FrameHostProcesses.HostProcessName) ||
            IsNoFrame(windowHandle))
        {
            return null;
        }

        IReadOnlyList<int> shown = HostedInWindow(windowHandle);
        for (int waitedMs = 0; shown.Count == 0 && waitedMs < FrameContentTimeoutMs; waitedMs += FrameContentPollMs)
        {
            Wait(FrameContentPollMs);
            shown = HostedInWindow(windowHandle);
        }
        if (shown.Count == 0)
        {
            return AgentFailure.Repairable(
                FrameContentUnknownCode,
                $"{FrameContentUnknownCode}: the application shown by this window of process {processId} " +
                $"could not be read after {FrameContentTimeoutMs} ms, so nothing was sent. If the window is minimized, " +
                $"call manage_window(action=\"restore\", windowHandle={windowHandle}) first, then retry; " +
                "otherwise observe, then retry.",
                cause: FrameContentCause,
                suggestedTool: "observe_scene");
        }
        return DeniedContentRefusal(processId, shown);
    }

    // A menu or another popup of the frame host shows no application: waiting would not attach one.
    // A class that cannot be read keeps the window suspect.
    private static bool IsNoFrame(long windowHandle) =>
        WindowClassOf(windowHandle) is { Length: > 0 } windowClass &&
        !string.Equals(windowClass, FrameHostProcesses.FrameWindowClass, StringComparison.Ordinal);

    /// <summary>The answer when the action ran and what the frame then shows cannot be read.</summary>
    public static OperationResult FrameUnreadAfterAction(string action, long windowHandle) =>
        AgentFailure.Repairable(
            FrameContentUnknownCode,
            $"{FrameContentUnknownCode}: {action} was applied to window {windowHandle}, but the application " +
            "it shows could not be read. Observe, then check again.",
            cause: FrameContentCause,
            suggestedTool: "observe_scene");

    /// <summary>
    /// Why a window of the frame host may not be closed while a deny list is set, or null.
    /// Asked before the close is posted: a minimized application cannot be read at all.
    /// </summary>
    public static OperationResult? FrameCloseRefusal(int processId, long windowHandle)
    {
        if (!IsListSet(DeniedProcessNamesVariable) ||
            !IsProcessNamed(processId, FrameHostProcesses.HostProcessName))
        {
            return null;
        }

        IReadOnlyList<int> shown = HostedInWindow(windowHandle);
        return shown.Count > 0
            ? DeniedContentRefusal(processId, shown)
            : AgentFailure.Repairable(
                FrameContentUnknownCode,
                $"{FrameContentUnknownCode}: the application shown by window {windowHandle} of process {processId} " +
                "cannot be read (it is probably minimized), so nothing was sent. Call " +
                "manage_window(action=\"restore\", windowHandle) first, then retry.",
                cause: FrameContentCause,
                suggestedTool: "manage_window",
                suggestedArgs: new { action = "restore", windowHandle, processId });
    }

    /// <summary>
    /// Whether the title of a window of the frame host is kept back while a deny list is set:
    /// a minimized application is detached, so what the title belongs to cannot be told.
    /// </summary>
    public static bool IsFrameTitleHidden(string processName, long windowHandle) =>
        IsListSet(DeniedProcessNamesVariable) &&
        IsNamed([FrameHostProcesses.HostProcessName], processName) &&
        HostedInWindow(windowHandle).Count == 0;

    private static OperationResult? DeniedContentRefusal(int processId, IReadOnlyList<int> shown)
    {
        foreach (int hosted in shown)
        {
            if (DeniedNameOf(hosted) is { } name)
            {
                return AgentFailure.TargetRefused(
                    $"{PolicyDeniedCode}: Process {hosted} ({name}), shown by the window of process {processId}, " +
                    $"is denied by {DeniedProcessNamesVariable}.");
            }
        }
        return null;
    }

    /// <summary>
    /// Why the tree of this process may not be killed while a deny list is set, or
    /// null. Allow lists are not applied: helper processes are rarely listed.
    /// </summary>
    public static string? DeniedDescendantRefusal(int processId)
    {
        if (!IsListSet(DeniedProcessNamesVariable))
        {
            return null;
        }
        if (ListDescendants(processId) is not { } descendants)
        {
            return $"{PolicyDeniedCode}: the processes started by process {processId} cannot be listed while " +
                   $"{DeniedProcessNamesVariable} is set. Nothing was closed.";
        }
        foreach (int descendant in descendants)
        {
            if (DeniedNameOf(descendant) is { } name)
            {
                return $"{PolicyDeniedCode}: Process {processId} started process {descendant} ({name}), which is " +
                       $"denied by {DeniedProcessNamesVariable}. Nothing was closed.";
            }
        }
        return null;
    }

    // Only an owner's refusal ends a batch here: any other one is left to the step itself.
    private static OperationResult? StepRefusal(int processId, bool acts)
    {
        bool allowed = acts
            ? TryAuthorizeInput(processId, out string error)
            : TryAuthorizeProcess(processId, out error);
        return allowed || AgentFailure.OwnerRefusalCode(error) is null ? null : AgentFailure.TargetRefused(error);
    }

    /// <summary>
    /// Why a drag may not be released on the window of this process, or null.
    /// Process 0 stands for a window whose owner cannot be read.
    /// </summary>
    public static string? DropRecipientRefusal(int processId)
    {
        if (processId == 0)
        {
            return HasProcessLists
                ? $"{PolicyDeniedCode}: the owner of the window under the drop point cannot be read while a process list is set."
                : null;
        }
        return TryAuthorizeInput(processId, out string error) ? null : error;
    }

    /// <summary>
    /// Why this capture is refused while a process list is set, or null: a screen
    /// copy that accepts covering windows can show a refused application.
    /// </summary>
    public static string? OccludedCaptureRefusal(CaptureSource source, bool allowOccluded) =>
        allowOccluded && source == CaptureSource.Screen && HasProcessLists
            ? $"{PolicyDeniedCode}: allowOccluded=true with captureSource='screen' could show a refused application " +
              "while a process list is set. Use captureSource='window'."
            : null;

    // The name that denies this process, or null. A process that no longer runs
    // is not denied, so closing it stays a success.
    private static string? DeniedNameOf(int processId)
    {
        string[] denied = SplitList(Environment.GetEnvironmentVariable(DeniedProcessNamesVariable));
        if (denied.Length == 0)
        {
            return null;
        }
        ProcessNameReading reading = ReadProcessName(processId);
        if (!reading.Running)
        {
            return null;
        }
        if (reading.Name is not { } name)
        {
            return UnreadableName;
        }
        if (IsNamed(denied, name))
        {
            return name;
        }
        // A packaged application shows inside the shared frame host.
        bool frameShowsDenied =
            IsNamed([FrameHostProcesses.HostProcessName], name) &&
            HostedByFrame(processId)
                .Select(ReadProcessName)
                .Any(hosted => hosted.Running && (hosted.Name is null || IsNamed(denied, hosted.Name)));
        return frameShowsDenied ? name : null;
    }

    private static bool IsProcessNamed(int processId, string expected) =>
        ReadProcessName(processId).Name is { } name && IsNamed([expected], name);

    private static WebViewOwner ReadRunningWebViewOwner(int processId)
    {
        try
        {
            return new WebViewOwner(true, new WebView2Detector().OwnerProcessId(processId));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new WebViewOwner(false, null);
        }
    }

    private static bool IsNamed(string[] names, string processName) =>
        names.Any(name => string.Equals(
            WithoutExecutableSuffix(name), WithoutExecutableSuffix(processName), StringComparison.OrdinalIgnoreCase));

    private static string WithoutExecutableSuffix(string name) =>
        name.EndsWith(ExecutableSuffix, StringComparison.OrdinalIgnoreCase)
            ? name[..^ExecutableSuffix.Length]
            : name;

    private static bool IsListSet(string variable) =>
        SplitList(Environment.GetEnvironmentVariable(variable)).Length > 0;

    private static ProcessNameReading ReadRunningProcessName(int processId)
    {
        using Process? process = TryGetProcessById(processId);
        if (process is null)
        {
            return new ProcessNameReading(false, null);
        }
        try
        {
            return new ProcessNameReading(true, process.ProcessName);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new ProcessNameReading(!HasExited(process), null);
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static Process? TryGetProcessById(int processId)
    {
        try
        {
            return Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static OperationResult? DryRunMutation(string action, object? preview)
    {
        return IsDryRunEnabled
            ? OperationResult.OkWith(new { dryRun = true, action, preview })
            : null;
    }

    /// <summary>
    /// Gate for an action that changes the screen: the dry-run preview when dry-run
    /// is on, else a <c>user_active</c> refusal when the yield-to-user policy says
    /// a human is using the desktop, else null (proceed).
    /// </summary>
    public static OperationResult? GuardMutation(string action, object? preview) =>
        GuardMutation(action, preview, ReadSessionLock, ReadYield);

    /// <summary>
    /// The same gate for an action that sends no input and takes no focus: it runs
    /// while a person uses the desktop, and only that check is skipped.
    /// </summary>
    public static OperationResult? GuardBackgroundMutation(string action, object? preview) =>
        GuardMutation(action, preview, ReadSessionLock, static () => (YieldRefusal?)null);

    internal static OperationResult? GuardMutation(
        string action,
        object? preview,
        Func<string?> checkSessionLocked,
        Func<string?> checkYield) =>
        DryRunMutation(action, preview) ??
        (checkSessionLocked() is { } sessionLocked ? OperationResult.Failure(sessionLocked) : null) ??
        (checkYield() is { } userActive ? OperationResult.Failure(userActive) : null);

    internal static OperationResult? GuardMutation(
        string action,
        object? preview,
        Func<SessionLockRefusal?> checkSessionLocked,
        Func<YieldRefusal?> checkYield) =>
        DryRunMutation(action, preview) ??
        (checkSessionLocked() is { } sessionLocked ? UserActivityRefusals.ToResult(sessionLocked) : null) ??
        (checkYield() is { } userActive ? UserActivityRefusals.ToResult(userActive) : null);

    /// <summary>
    /// A packaged application has no path to compare, so it is refused while a
    /// list of allowed executables is set. While a deny list is set, the name of
    /// its program must be readable and not denied.
    /// </summary>
    public static bool TryAuthorizePackagedLaunch(
        string appId, Func<string?> readExecutableName, out string error)
    {
        if (IsListSet(AllowedExecutablePathsVariable))
        {
            error = $"{PolicyDeniedCode}: Packaged application \"{appId}\" has no executable path to compare with {AllowedExecutablePathsVariable}.";
            return false;
        }

        error = string.Empty;
        string[] denied = SplitList(Environment.GetEnvironmentVariable(DeniedProcessNamesVariable));
        if (denied.Length == 0)
        {
            return true;
        }

        string? name = readExecutableName();
        if (name is null)
        {
            error = $"{PolicyDeniedCode}: The executable of packaged application \"{appId}\" cannot be read while {DeniedProcessNamesVariable} is set.";
        }
        else if (IsNamed(denied, name))
        {
            error = $"{PolicyDeniedCode}: Packaged application \"{appId}\" ({name}) is denied by {DeniedProcessNamesVariable}.";
        }
        return error.Length == 0;
    }

    /// <summary>
    /// Refuses launch variables while a list of allowed executables is set: a
    /// loader variable can run other code inside an allowed program.
    /// </summary>
    public static bool TryAuthorizeLaunchEnvironment(
        IReadOnlyDictionary<string, string?>? environment, out string error)
    {
        error = environment is { Count: > 0 } && IsListSet(AllowedExecutablePathsVariable)
            ? $"{PolicyDeniedCode}: environment cannot be set while {AllowedExecutablePathsVariable} is set."
            : string.Empty;
        return error.Length == 0;
    }

    /// <summary>
    /// A starter such as an updater names the program it runs in its own arguments: while a deny
    /// list is set, no .exe token of a Start menu entry may be denied. Never the caller's arguments.
    /// </summary>
    public static bool TryAuthorizeEntryArguments(string? arguments, out string error)
    {
        error = string.Empty;
        string[] denied = SplitList(Environment.GetEnvironmentVariable(DeniedProcessNamesVariable));
        if (denied.Length == 0 || string.IsNullOrEmpty(arguments))
        {
            return true;
        }
        string? named = ArgumentTokens(arguments)
            .Where(token => token.EndsWith(ExecutableSuffix, StringComparison.OrdinalIgnoreCase))
            .Select(token => Path.GetFileName(token))
            .FirstOrDefault(file => IsNamed(denied, file));
        if (named is null)
        {
            return true;
        }
        error = $"{PolicyDeniedCode}: the entry names {named} in its arguments, denied by {DeniedProcessNamesVariable}.";
        return false;
    }

    // A quoted part keeps its spaces; '=' separates an option from its value in or out of quotes.
    private static IEnumerable<string> ArgumentTokens(string arguments) =>
        ArgumentToken().Matches(arguments)
            .SelectMany(match => match.Value.Trim('"').Split('=', StringSplitOptions.RemoveEmptyEntries))
            .Select(token => token.Trim());

    [GeneratedRegex("\"[^\"]*\"|[^\\s\"=]+", RegexOptions.CultureInvariant)]
    private static partial Regex ArgumentToken();

    /// <summary>
    /// Why this whole process may not be killed, or null: the shell and the frame
    /// host show windows of the desktop and of other applications.
    /// </summary>
    public static string? SharedHostRefusal(int processId) =>
        ReadProcessName(processId).Name is { } name &&
        IsNamed([FrameHostProcesses.HostProcessName, AppLauncher.ShellProcessName], name)
            ? $"{SharedHostCode}: process {processId} ({name}) is shared by other windows and applications, " +
              "so it is not closed as a whole. Close one window with close_app(windowHandle)."
            : null;

    public static bool TryAuthorizeLaunch(string executablePath, out string error)
    {
        error = string.Empty;
        string[] denied = SplitList(Environment.GetEnvironmentVariable(DeniedProcessNamesVariable));
        if (denied.Length > 0 && IsNamed(denied, Path.GetFileName(Path.GetFullPath(executablePath))))
        {
            error = $"{PolicyDeniedCode}: Executable \"{Path.GetFullPath(executablePath)}\" is denied by {DeniedProcessNamesVariable}.";
            return false;
        }

        string[] allowedPaths = SplitList(Environment.GetEnvironmentVariable(AllowedExecutablePathsVariable));
        if (allowedPaths.Length == 0)
        {
            return true;
        }

        string fullPath = Path.GetFullPath(executablePath);
        if (allowedPaths.Any(path =>
                string.Equals(Path.GetFullPath(path), fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        error = $"{PolicyDeniedCode}: Executable \"{fullPath}\" is denied by {AllowedExecutablePathsVariable}.";
        return false;
    }

    private static string[] SplitList(string? raw)
    {
        return string.IsNullOrWhiteSpace(raw)
            ? Array.Empty<string>()
            : raw.Split(ListSeparators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool IsTruthy(string? raw)
    {
        return string.Equals(raw, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "on", StringComparison.OrdinalIgnoreCase);
    }
}
