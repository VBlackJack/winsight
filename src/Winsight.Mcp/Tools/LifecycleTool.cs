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
using System.Text.Json;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

[McpServerToolType]
public static class LifecycleTool
{
    [McpServerTool(Name = "launch_app", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Start an application and wait until its window is actually present before returning, " +
                 "so you never race a still-initializing UI. Automatically binds the launched process as the " +
                 "session target unless setAsTarget=false, so follow-up tools need no set_target call. " +
                 "targetSet=false with targetError means the target was refused and none is set. " +
                 "Returns an OperationResult whose data carries the new processId and a classified window " +
                 "descriptor (kind, bounds, etc.) ready to drive, with no follow-up list_windows/poll needed. " +
                 "When a stub launcher or app execution alias exits with code 0 and hands off to another " +
                 "process (for example Windows 11 Notepad), binds to a new window matching the title, executable " +
                 "name or package and reports handedOffToProcessId. A handoff_unconfirmed failure means the app " +
                 "was started but not identified: use set_target on one of data.candidates, do not relaunch.")]
    public static string LaunchApp(
        AppLauncher launcher,
        SessionTarget target,
        ApplicationProfiles profiles,
        [Description("Absolute path to the executable to launch.")]
        string path,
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
        bool setAsTarget = true)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            // Authorized first, so a dry run never previews a launch the real call would refuse.
            if (!ToolAccessPolicy.TryAuthorizeLaunch(path, out string policyError))
            {
                return JsonSerializer.Serialize(AgentFailure.TargetRefused(policyError), JsonOptions.Default);
            }
            if (ToolAccessPolicy.GuardMutation("launch_app", new { path, arguments, workingDirectory }) is { } gated)
            {
                return JsonSerializer.Serialize(gated, JsonOptions.Default);
            }
            OperationResult result = launcher.Launch(
                path, arguments, workingDirectory, waitForWindowTitle, timeoutMs);
            if (result.Success && result.Data is LaunchResult launched)
            {
                bool targetSet = false;
                string? targetError = null;
                if (setAsTarget)
                {
                    targetSet = target.TrySet(launched.ProcessId, out string refusal);
                    if (!targetSet)
                    {
                        // Keeping the old target would let the next call act on the wrong application.
                        target.ClearDefault();
                        targetError = $"{refusal} The previous session target was cleared.";
                    }
                }

                // A refused process is content too: no window title, no profile lookup.
                bool readable = ToolAccessPolicy.TryAuthorizeProcess(launched.ProcessId, out _);
                if (!readable)
                {
                    launched = launched with { Window = launched.Window with { Title = string.Empty } };
                }
                IReadOnlyList<string> matchingProfiles =
                    readable ? profiles.FindMatchingNames(launched.ProcessId) : [];
                result = OperationResult.OkWith(launched with
                {
                    MatchingProfiles = matchingProfiles.Count > 0 ? matchingProfiles : null,
                    TargetSet = targetSet,
                    TargetError = targetError,
                });
            }
            return JsonSerializer.Serialize(result, JsonOptions.Default);
        });
    }

    [McpServerTool(Name = "close_app", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Close a process by id. By default requests a graceful shutdown (CloseMainWindow) and " +
                 "fails with still_running and the process's blockingWindows (modal first) if it does not " +
                 "exit within timeoutMs; set force=true to kill the process tree immediately. " +
                 "access_denied means the process is out of reach (usually elevated). A process that is " +
                 "already gone is reported as success.")]
    public static string CloseApp(
        AppLauncher launcher,
        SessionTarget target,
        [Description("Kill the process tree immediately instead of requesting a graceful close.")]
        bool force = false,
        [Description("Process id to close (from launch_app or list_windows). Optional; falls back to the session default set by set_target.")]
        int? processId = null,
        [Description("Milliseconds to wait for a graceful close. Default 5000; 1 to 30000.")]
        int timeoutMs = AppLauncher.DefaultCloseGraceMs)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            if (!target.TryResolveForInput(processId, out int pid, out string targetError))
            {
                return JsonSerializer.Serialize(AgentFailure.TargetRefused(targetError), JsonOptions.Default);
            }
            if (ToolAccessPolicy.GuardMutation("close_app", new { processId = pid, force, timeoutMs }) is { } gated)
            {
                return JsonSerializer.Serialize(gated, JsonOptions.Default);
            }
            OperationResult result = launcher.Close(pid, force, timeoutMs);
            if (result.Success)
            {
                target.Forget(pid);
            }
            return JsonSerializer.Serialize(result, JsonOptions.Default);
        });
    }
}
