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
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

/// <summary>
/// Shared-desktop awareness: is a person using this screen right now? Both
/// tools only read; neither sends input.
/// </summary>
[McpServerToolType]
public static class UserActivityTool
{
    private const string ProcessIdDescription =
        "Process whose foreground window title may be returned. Optional: falls back to the session " +
        "target. Titles of other processes are always withheld.";

    [McpServerTool(Name = "get_user_activity", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Report whether a person is using this desktop, before taking the mouse or keyboard. " +
                 "Returns humanIdleMs (time since the last input not attributed to Winsight; null if none " +
                 "was seen), lastInputAgeMs, lastInputSource (human, winsight, other_injected when " +
                 "WINSIGHT_INPUT_HOOK=1 is enabled, or periodic_micro_move when WINSIGHT_IGNORE_PERIODIC_MICRO_MOVES=1 " +
                 "filters a hardware mouse jiggler), foreground (handle, processId, processName; title only " +
                 "for the target process), sessionLocked, sessionLockSource (wts, input_desktop, unknown), " +
                 "yieldToUserMs, userActive, yieldOverridden (true " +
                 "only when the human enabled WINSIGHT_YIELD_OVERRIDE=1 in host config), and diagnostics " +
                 "(inputKind, cursorMoved, cursorPosition, inputHookActive, inputHookWarning, " +
                 "lastInputInjectedByOther, recentInputs, periodicMicroMoveFilterEnabled, " +
                 "periodicMicroMoveThresholdPx, lastInputIgnoredAsPeriodicMicroMove). Read-only.")]
    public static string GetUserActivity(
        UserActivityMonitor monitor,
        SessionTarget target,
        [Description(ProcessIdDescription)]
        int? processId = null)
    {
        return ToolSafety.SafeInvoke(() =>
            JsonSerializer.Serialize(
                OperationResult.OkWith(monitor.Read(RevealTitleFor(processId, target))),
                JsonOptions.Default));
    }

    [McpServerTool(Name = "wait_for_user_idle", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Wait until nobody has touched the mouse or keyboard for idleMs (Winsight's own input " +
                 "excluded), or until the full timeoutMs elapses. Call it after user_active or " +
                 "foreground_changed, with a real timeout (for example idleMs=3000, timeoutMs=30000), then " +
                 "call observe_scene again before acting. When WINSIGHT_YIELD_TO_USER_MS is set, actions " +
                 "check for a person themselves and send nothing, so do not call it before each action; when it " +
                 "is not set, call it once before the first action on a shared screen. Returns " +
                 "{ idle, waitedMs, idleMs, activity }; on timeout fails with timed_out and the same data. " +
                 "activity.diagnostics is left out on success and shortened on timeout unless " +
                 "includeDiagnostics is true. Never sends input.")]
    public static Task<string> WaitForUserIdle(
        UserActivityMonitor monitor,
        SessionTarget target,
        [Description("Required quiet period in milliseconds (1 to 600000).")]
        int idleMs,
        [Description("Maximum wait in milliseconds (0 to 600000). 0 checks once.")]
        int timeoutMs,
        [Description(ProcessIdDescription)]
        int? processId = null,
        [Description("Return the full activity.diagnostics, as get_user_activity does. Default false.")]
        bool includeDiagnostics = false,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return ToolSafety.SafeInvokeAsync(async () =>
        {
            Action<long, int, bool?>? onProgress = progress is null
                ? null
                : (waitedMs, totalMs, completedIdle) => progress.Report(new ProgressNotificationValue
                {
                    Progress = waitedMs,
                    Total = totalMs,
                    Message = completedIdle switch
                    {
                        true => "Desktop is idle.",
                        false => "Wait for user idle timed out.",
                        null => $"Waiting for user idle ({waitedMs}/{totalMs} ms)...",
                    },
                });

            int? capMs = timeoutMs <= UserActivityMonitor.MaxWaitTimeoutMs ? CallCapPolicy.CapFor(timeoutMs) : null;
            OperationResult result = await monitor.WaitForIdleAsync(
                idleMs,
                capMs ?? timeoutMs,
                revealTitleFor: RevealTitleFor(processId, target),
                onProgress: onProgress,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Serialize(
                CallCapPolicy.Report(ShapeWaitResult(result, includeDiagnostics), capMs, timeoutMs),
                JsonOptions.Default);
        }, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Drop the diagnostics that make up most of a wait response: all of them on
    /// success, the bulky part on timeout, where the rest still explains the wait.
    /// </summary>
    internal static OperationResult ShapeWaitResult(OperationResult result, bool includeDiagnostics)
    {
        if (includeDiagnostics || result.Data is not UserIdleWaitResult wait)
        {
            return result;
        }
        UserActivityDiagnostics? diagnostics = result.Success || wait.Activity.Diagnostics is null
            ? null
            // Null is left off the wire (WhenWritingNull).
            : wait.Activity.Diagnostics with { InputContext = null, RecentInputs = null! };
        return result with
        {
            Data = wait with { Activity = wait.Activity with { Diagnostics = diagnostics } },
        };
    }

    internal static int[] RevealTitleFor(int? processId, SessionTarget target) =>
        (processId ?? target.ProcessId) is int pid && ToolAccessPolicy.TryAuthorizeProcess(pid, out _) ? [pid] : [];
}
