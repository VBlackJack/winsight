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
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

public static partial class AgentExperienceTool
{
    private static readonly string[] YieldRecoveryLoop =
    [
        "1. Call wait_for_user_idle with a real timeout (for example idleMs=3000, timeoutMs=30000) and wait for idle=true.",
        "2. Call observe_scene to refresh expiring eN element references and confirm the window state did not change.",
        "3. Act with act_verified (or pass backgroundOnly=true when UIA patterns suffice without touching mouse/keyboard).",
        "4. If timed_out repeats while nobody is touching the machine, inspect get_user_activity diagnostics (cursorMoved, recentInputs, inputKind). Only the human can enable WINSIGHT_INPUT_HOOK=1 (separates hardware from foreign injected input) or WINSIGHT_YIELD_OVERRIDE=1 (logged host-only per-session override) in server environment configuration.",
    ];
    [McpServerTool(Name = "get_session_memory", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Return Winsight's session memory: recent observed locators, recent repairable failures and lastBatch, the steps of the last batch.")]
    public static string GetSessionMemory(SessionTarget target, SessionMemory memory)
    {
        return ToolSafety.SafeInvoke(() =>
            JsonSerializer.Serialize(OperationResult.OkWith(memory.Snapshot(target.ProcessId)), JsonOptions.Default));
    }

    [McpServerTool(Name = "clear_session_memory", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Clear Winsight's session memory without clearing the session target.")]
    public static string ClearSessionMemory(SessionMemory memory)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            memory.Clear();
            return JsonSerializer.Serialize(OperationResult.Ok(), JsonOptions.Default);
        });
    }

    [McpServerTool(Name = "get_agent_state", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Return compact agent-oriented state: target, guardrails, recent memory, last failure, " +
                 "and available recipes. Use this when the agent is unsure what context it has.")]
    public static string GetAgentState(SessionTarget target, SessionMemory memory)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            SessionMemorySnapshot snapshot = memory.Snapshot(target.ProcessId);
            StopReading stop = StopSignal.Current.Read();
            SessionFailure? lastFailure = snapshot.Failures.Count > 0 ? snapshot.Failures[0] : null;
            var data = new
            {
                target = new
                {
                    processId = target.ProcessId,
                    hasTarget = target.ProcessId.HasValue,
                },
                guardrails = new
                {
                    dryRun = ToolAccessPolicy.IsDryRunEnabled,
                    allowedProcessIdsConfigured = IsConfigured(ToolAccessPolicy.AllowedProcessIdsVariable),
                    allowedProcessNamesConfigured = IsConfigured(ToolAccessPolicy.AllowedProcessNamesVariable),
                    allowedExecutablesConfigured = IsConfigured(ToolAccessPolicy.AllowedExecutablePathsVariable),
                    deniedProcessNamesConfigured = IsConfigured(ToolAccessPolicy.DeniedProcessNamesVariable),
                    ownHostProtected = ToolAccessPolicy.IsOwnHostProtected,
                    stoppedByUser = stop.Stopped,
                    stoppedSinceUtc = stop.SinceUtc,
                    yieldToUserMs = UserActivityPolicy.YieldToUserMs,
                    yieldOverrideEnabled = UserActivityPolicy.IsYieldOverridden,
                    inputHookEnabled = UserActivityPolicy.IsInputHookEnabled,
                    traceEnabled = TraceRecorder.IsEnabled,
                    traceDirectory = TraceRecorder.CurrentDirectory,
                },
                memory = snapshot,
                lastFailure,
                recommendedNextStep = ResolveRecommendedNextStep(snapshot, target.ProcessId, stop.Stopped),
                recipes = AgentRecipeCatalog.All.Select(recipe => new { recipe.Id, recipe.Goal, recipe.WhenToUse }),
            };
            return JsonSerializer.Serialize(OperationResult.OkWith(data), JsonOptions.Default);
        });
    }

    [McpServerTool(Name = "get_winsight_guide", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Return a compact embedded guide for agents: preferred workflows, repair loops, and when to use " +
                 "high-level tools. Also reports the server build this session runs (version, buildTimeUtc), the " +
                 "exact registeredTools, and newerBuildAvailable: when it is true, or a tool named in docs is " +
                 "missing from registeredTools, the client session is stale and must be restarted.")]
    public static string GetWinsightGuide(McpServer? server = null)
    {
        return ToolSafety.SafeInvoke(() =>
            JsonSerializer.Serialize(
                OperationResult.OkWith(new
                {
                    server = ServerBuildInfo.Describe(
                        server?.ServerOptions.ToolCollection?.Select(tool => tool.ProtocolTool.Name) ?? []),
                    defaultLoop = DefaultLoop,
                    yieldRecoveryLoop = YieldRecoveryLoop,
                    screenTextRule = McpServerConfiguration.ScreenTextRule,
                    preferredTools = new
                    {
                        perceive = "observe_scene",
                        state = "get_agent_state",
                        cautiousAction = "act_verified",
                        batchAction = "run_steps",
                        locatorRepair = "repair_locator",
                        replay = "replay_steps",
                        sharedDesktop = "get_user_activity",
                        coordinateClick = "click_point focusWindow=true",
                        textWithoutElement = "type_keys",
                        visualSync = "wait_for_visual_change / wait_for_visual_stable",
                        readDrawnText = "read_text_visually",
                    },
                    errorPolicy = new
                    {
                        missing_target = "call set_target or pass processId",
                        locator_ambiguous = "use candidates[0].locatorArgs or add index",
                        locator_not_found = "call repair_locator with the failed label/id",
                        policy_denied = "the owner set this limit on which processes and programs may be used: continue without it or tell the user, do not work around it (WINSIGHT_ALLOWED_* and WINSIGHT_DENIED_PROCESS_NAMES)",
                        own_host_protected = "the owner keeps input away from the processes hosting this server: continue without it or tell the user, do not work around it (WINSIGHT_ALLOW_OWN_HOST is not set)",
                        stopped_by_user = "the person stopped Winsight: stop, tell the user and wait; do not retry and do not work around it",
                        user_active = "call wait_for_user_idle with a real timeout (e.g. idleMs=3000, timeoutMs=30000), then observe_scene, then act; check get_user_activity diagnostics if phantom input persists",
                        session_locked = "the Windows desktop session is locked: unlock the session before dispatching UI input (read-only tools keep working)",
                        foreground_changed = "the batch stopped untouched: wait_for_user_idle, observe_scene, rerun the rest",
                        batch_cancelled = "cancelled or lost batch: get_agent_state gives memory.lastBatch, the steps that ran; do not rerun them blindly",
                        cursor_moved = "something moved the pointer during the settle: get_user_activity, then retry",
                        move_not_applied = "the pointer never left its start position (not human input): inspect attemptTraces, integrity and inputContext, or call diagnose_pointer",
                        foreground_rejects_synthetic_input = "the foreground host rejects synthetic input (e.g. VMware with a powered-on VM in the active tab): switch tab or foreground window, use UIA patterns, or vmsight for guest input",
                        uipi_blocked = "target runs at a higher integrity level than Winsight: restart Winsight at the same integrity level",
                        clipboard_disabled = "the owner set this limit: continue without the clipboard (type_keys mode=keys) or tell the user, do not work around it (WINSIGHT_ALLOW_CLIPBOARD is not set)",
                        ocr_unavailable = "no installed OCR component shares the requested language or its script: pass language with one of the installed OCR languages listed in the error, or add the component under Settings, Time and language",
                        ocr_language_invalid = "the language tag is not well-formed BCP-47: pass a tag such as one of the installed OCR languages listed in the error (for example en-US or fr-FR)",
                        timed_out = "the condition never held: observe or capture, then adjust the wait or the action",
                        any_change_unrelated = "act_verified with expect.kind=any_change verified only via elements unrelated to the target (not the target, not its descendants, not a new window): replace any_change with a strict kind (window_open, selected, value, toggle, name, exists, absent) for deterministic verification",
                    },
                    recipes = AgentRecipeCatalog.All,
                }),
                JsonOptions.Default));
    }


    private static bool IsConfigured(string variableName) =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variableName));

    // An owner's refusal suggests no tool: another one would be a way around it.
    private static void RecordTargetFailure(SessionMemory memory, string toolName, string error)
    {
        string? ownerCode = AgentFailure.OwnerRefusalCode(error);
        memory.RecordFailure(toolName, ownerCode ?? "missing_target", error, ownerCode is null ? "set_target" : null);
    }

    private static string ResolveRecommendedNextStep(SessionMemorySnapshot snapshot, int? processId, bool stopped)
    {
        if (stopped)
        {
            return "the person stopped Winsight: tell the user and wait";
        }
        // A past stop is not listed: the switch above tells whether it still holds.
        if (snapshot.Failures.Count > 0 && snapshot.Failures[0].Code is
                ToolAccessPolicy.PolicyDeniedCode or ToolAccessPolicy.OwnHostProtectedCode)
        {
            return "tell the user: the owner set this limit";
        }
        if (processId is null)
        {
            return "call launch_app, or list_windows then set_target";
        }
        if (snapshot.Failures.Count > 0 && snapshot.Failures[0] is { SuggestedTool: not null } failure)
        {
            return $"recover with {failure.SuggestedTool} for {failure.Code}";
        }
        if (snapshot.LastObservationUtc is null)
        {
            return "call observe";
        }
        return "plan_steps, run_steps dryRun=true, then act_and_observe or run_steps dryRun=false";
    }

}
