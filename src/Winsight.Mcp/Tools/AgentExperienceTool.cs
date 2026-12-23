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
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

[McpServerToolType]
public static partial class AgentExperienceTool
{
    private const string ObservePrefix = "observe-";
    private const int DefaultStableForMs = 350;
    private static readonly char[] TermSeparators = { ' ', '-', '_', '.', ':' };
    private static readonly string[] DefaultLoop =
    {
        "observe_desktop (full tool profile) if you do not know what is open; " +
        "launch_app (it sets the target), or list_windows then set_target (pick by processName/className; includeTitles=true only to find an app by title)",
        "observe_scene to get expiring references, windows, states and supported actions",
        "act_verified with an explicit postcondition and dryRun=true to preview",
        "act_verified with dryRun=false, then inspect verified and dispatched separately",
        "observe again after every dispatch; never blindly repeat dispatched_unconfirmed",
        "observe_dom_scene for authorized WebView2 or locate_scene_target for configured vision",
        "save_app_profile and run_app_profile for version-pinned reusable workflows",
    };

    [McpServerTool(Name = "observe", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("One-stop perception tool for agents. It returns the target windows, actionable " +
                 "elements with ready-to-use locators, likely next actions, recent session memory, " +
                 "and optionally a screenshot path. Use this before acting on an unfamiliar UI instead " +
                 "of manually combining list_windows + describe_ui + capture_screenshot.")]
    public static string Observe(
        WindowDiscovery discovery,
        AffordanceScanner scanner,
        WindowCapture capture,
        SessionTarget target,
        SessionMemory memory,
        [Description("Scope the observation to the first window whose title contains this text.")]
        string? windowTitle = null,
        [Description("Include a screenshot path in the response. The image is written to WINSIGHT_OUTPUT_DIR.")]
        bool includeScreenshot = false,
        [Description("Capture source when includeScreenshot=true: 'window' (default, PrintWindow on one HWND) or 'screen' " +
                     "(DWM-composited desktop rectangle of the target window bounds, showing popups/menus/tooltips).")]
        string captureSource = CaptureSourceParser.WindowName,
        [Description("When includeScreenshot=true and captureSource='screen', allow capturing even when another process window " +
                     "occludes the target window (default false). Minimized or invisible targets are still refused.")]
        bool allowOccluded = false,
        [Description("Maximum actionable elements to return. Default 100.")]
        int maxResults = 100,
        [Description("Target process id. Optional; falls back to set_target.")]
        int? processId = null)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            if (!CaptureSourceParser.TryParse(captureSource, out CaptureSource parsedSource, out string? sourceError))
            {
                return JsonSerializer.Serialize(
                    AgentFailure.Repairable(
                        "invalid_argument",
                        sourceError!,
                        cause: "argument_validation",
                        suggestedTool: "observe",
                        suggestedArgs: new { captureSource = CaptureSourceParser.WindowName }),
                    JsonOptions.Default);
            }
            if (includeScreenshot &&
                ToolAccessPolicy.OccludedCaptureRefusal(parsedSource, allowOccluded) is { } occludedRefusal)
            {
                return JsonSerializer.Serialize(AgentFailure.TargetRefused(occludedRefusal), JsonOptions.Default);
            }
            if (!target.TryResolve(processId, out int pid, out string targetError))
            {
                RecordTargetFailure(memory, nameof(Observe), targetError);
                return JsonSerializer.Serialize(
                    AgentFailure.TargetRefused(targetError, () => AgentFailure.Repairable(
                        "missing_target",
                        targetError,
                        cause: "target_resolution",
                        suggestedTool: "set_target",
                        suggestedArgs: new { processId = "<target process id>" })),
                    JsonOptions.Default);
            }
            if (maxResults <= 0 || maxResults > UiaDefaults.MaxDescribeResults)
            {
                string error = $"maxResults must be between 1 and {UiaDefaults.MaxDescribeResults}.";
                return JsonSerializer.Serialize(
                    AgentFailure.Repairable(
                        "invalid_argument",
                        error,
                        cause: "argument_validation",
                        suggestedTool: "observe",
                        suggestedArgs: new { maxResults = 100 }),
                    JsonOptions.Default);
            }

            IReadOnlyList<WindowDescriptor> windows = discovery.List(pid);
            UiScan scan = Scan(scanner, pid, windowTitle, maxResults);
            IReadOnlyList<UiInteractable> elements = scan.Elements;
            memory.RecordObservation(pid, windowTitle, elements);

            ScreenshotResult? screenshot = null;
            string? screenshotError = null;
            if (includeScreenshot)
            {
                try
                {
                    screenshot = capture.Capture(
                        pid,
                        ScreenshotOutput.BuildTimestampedPath(ObservePrefix),
                        windowTitle,
                        mainWindow: false,
                        captureSource: parsedSource,
                        allowOccluded: allowOccluded);
                }
                catch (TargetNotRespondingException ex)
                {
                    // What was read stands without its picture.
                    screenshotError = ex.Message;
                }
            }

            var response = new
            {
                processId = pid,
                observedAtUtc = DateTime.UtcNow,
                windowTitle,
                windows,
                elements,
                truncated = scan.Truncated,
                truncationReason = scan.TruncationReason,
                nextActions = SuggestActions(elements, pid, windowTitle),
                screenshot,
                screenshotError,
                memory = memory.Snapshot(target.ProcessId),
            };
            return JsonSerializer.Serialize(OperationResult.OkWith(response), JsonOptions.Default);
        });
    }

    [McpServerTool(Name = "plan_steps", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Build a conservative run_steps draft from a natural-language goal and the current UI. " +
                 "This is a helper, not an LLM: it ranks visible controls and returns a proposed BatchStep " +
                 "plan that should be dry-run before execution.")]
    public static string PlanSteps(
        AffordanceScanner scanner,
        SessionTarget target,
        SessionMemory memory,
        [Description("Natural-language goal, e.g. 'click increment' or 'type hello in note'.")]
        string goal,
        [Description("Text to use when the plan chooses a type step.")]
        string? text = null,
        [Description("Expected value for an optional assertion step.")]
        string? expectedValue = null,
        [Description("Scope the plan to a window title substring.")]
        string? windowTitle = null,
        [Description("Target process id. Optional; falls back to set_target.")]
        int? processId = null)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            if (!target.TryResolve(processId, out int pid, out string targetError))
            {
                RecordTargetFailure(memory, nameof(PlanSteps), targetError);
                return JsonSerializer.Serialize(
                    AgentFailure.TargetRefused(targetError, () => AgentFailure.Repairable(
                        "missing_target",
                        targetError,
                        cause: "target_resolution",
                        suggestedTool: "set_target",
                        suggestedArgs: new { processId = "<target process id>" })),
                    JsonOptions.Default);
            }

            UiScan scan = Scan(scanner, pid, windowTitle, 100);
            IReadOnlyList<UiInteractable> elements = scan.Elements;
            memory.RecordObservation(pid, windowTitle, elements);
            List<RankedInteractable> ranked = RankElements(goal, elements, maxResults: 5);
            RankedInteractable? first = ranked.Count > 0 ? ranked[0] : null;
            UiInteractable? best = first?.Element;
            PlannedAgentAction plannedAction = AgentStepPlanner.ChooseAction(goal, text, best);
            List<BatchStep> steps = new();
            if (best is not null)
            {
                steps.Add(BuildStep(plannedAction.Action, best, text, pid, windowTitle));
                if (!string.IsNullOrEmpty(expectedValue))
                {
                    steps.Add(BuildAssertionStep(best, expectedValue, pid, windowTitle));
                }
            }

            var response = new
            {
                goal,
                confidence = first?.Score ?? 0,
                requiresReview = steps.Count == 0 || (first?.Score ?? 0) < 30 || plannedAction.RequiresReview,
                reviewReason = plannedAction.ReviewReason,
                suggestedTool = "run_steps",
                suggestedRun = new { dryRun = true, processId = pid, steps },
                candidates = ranked,
                truncated = scan.Truncated,
                truncationReason = scan.TruncationReason,
                memoryMatches = memory.Find(goal, pid, windowTitle, maxResults: 5),
            };
            return JsonSerializer.Serialize(OperationResult.OkWith(response), JsonOptions.Default);
        });
    }

    [McpServerTool(Name = "repair_locator", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Find likely replacement locators after a locator failed or became ambiguous. Searches " +
                 "the current UI plus session memory and returns ranked candidates with structured " +
                 "locator args usable in click_element/type_text/run_steps.")]
    public static string RepairLocator(
        AffordanceScanner scanner,
        SessionTarget target,
        SessionMemory memory,
        [Description("Human clue, failed name, AutomationId, label text, or previous locator string.")]
        string query,
        [Description("Scope repair to a window title substring.")]
        string? windowTitle = null,
        [Description("Target process id. Optional; falls back to set_target.")]
        int? processId = null)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            if (!target.TryResolve(processId, out int pid, out string targetError))
            {
                RecordTargetFailure(memory, nameof(RepairLocator), targetError);
                return JsonSerializer.Serialize(
                    AgentFailure.TargetRefused(targetError, () => AgentFailure.Repairable(
                        "missing_target",
                        targetError,
                        cause: "target_resolution",
                        suggestedTool: "set_target",
                        suggestedArgs: new { processId = "<target process id>" })),
                    JsonOptions.Default);
            }

            UiScan scan = Scan(scanner, pid, windowTitle, 100);
            IReadOnlyList<UiInteractable> elements = scan.Elements;
            memory.RecordObservation(pid, windowTitle, elements);
            var response = new
            {
                query,
                currentUi = RankElements(query, elements, maxResults: 10)
                    .Select(match => new
                    {
                        match.Score,
                        match.Reason,
                        match.Element,
                        locatorArgs = LocatorArgs(match.Element),
                    }),
                truncated = scan.Truncated,
                truncationReason = scan.TruncationReason,
                memory = memory.Find(query, pid, windowTitle, maxResults: 10),
                suggestedTool = "run_steps",
                suggestedArgs = new
                {
                    dryRun = true,
                    note = "Use currentUi[0].locatorArgs when the top candidate matches the intended control.",
                },
                fallbackTool = "observe",
            };
            return JsonSerializer.Serialize(OperationResult.OkWith(response), JsonOptions.Default);
        });
    }

    [McpServerTool(Name = "act_and_observe", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run one BatchStep and return before/after structural feedback. Use this when an agent " +
                 "wants to click/type/select once and immediately see the UI diff without manually calling " +
                 "snapshot_ui + run_steps + diff_ui.")]
    public static string ActAndObserve(
        StepRunner runner,
        UiSnapshotter snapshotter,
        AffordanceScanner scanner,
        WindowCapture capture,
        SessionTarget target,
        SessionMemory memory,
        [Description("Single BatchStep to execute. Mutating actions are dry-run when dryRun=true or WINSIGHT_DRY_RUN is set.")]
        BatchStep step,
        [Description("Scope observation to a window title substring.")]
        string? windowTitle = null,
        [Description("Include an after-action screenshot path.")]
        bool includeScreenshot = false,
        [Description("Validate and journal without clicking/typing/selecting.")]
        bool dryRun = false,
        [Description("Target process id. Optional; falls back to set_target.")]
        int? processId = null)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            if (processId is int explicitPid && step.ProcessId is int stepPid && explicitPid != stepPid)
            {
                return JsonSerializer.Serialize(
                    OperationResult.Failure("processId and step.processId must identify the same target."),
                    JsonOptions.Default);
            }
            int? requested = processId ?? step.ProcessId;
            string targetError;
            bool resolved = StepRunner.IsScreenStep(step.Action)
                ? target.TryResolveForInput(requested, out int pid, out targetError)
                : target.TryResolve(requested, out pid, out targetError);
            if (!resolved)
            {
                RecordTargetFailure(memory, nameof(ActAndObserve), targetError);
                return JsonSerializer.Serialize(
                    AgentFailure.TargetRefused(targetError, () => AgentFailure.Repairable(
                        "missing_target",
                        targetError,
                        cause: "target_resolution",
                        suggestedTool: "set_target",
                        suggestedArgs: new { processId = "<target process id>" })),
                    JsonOptions.Default);
            }

            bool effectiveDryRun = dryRun || ToolAccessPolicy.IsDryRunEnabled;
            BatchStep[] steps = [step with { ProcessId = pid }];
            if (!effectiveDryRun)
            {
                TypedSteps.Remember(memory, steps, pid);
            }
            UiSnapshot before = snapshotter.Capture(pid, windowTitle);
            BatchResult result = runner.Run(
                steps,
                pid,
                stopOnError: true,
                maxDurationMs: null,
                dryRun: effectiveDryRun,
                stopOnForegroundChange: true,
                observer: null,
                ToolAccessPolicy.BatchGuard,
                CancellationToken.None)
                with
            {
                DryRun = effectiveDryRun,
            };
            // The step may have brought a denied application into the frame: nothing of it is read.
            if (!ToolAccessPolicy.TryAuthorizeProcess(pid, out string unread))
            {
                var unobserved = new
                {
                    processId = pid,
                    dryRun = effectiveDryRun,
                    action = result,
                    notObserved = unread,
                };
                return JsonSerializer.Serialize(
                    AgentMacroResult.FromBatch("act_and_observe", result, unobserved), JsonOptions.Default);
            }
            UiSnapshot after = snapshotter.Capture(pid, windowTitle);
            UiChange change = UiDiffer.Diff(before, after);
            UiScan scan = Scan(scanner, pid, windowTitle, 100);
            IReadOnlyList<UiInteractable> elements = scan.Elements;
            memory.RecordObservation(pid, windowTitle, elements);

            ScreenshotResult? screenshot = null;
            string? screenshotError = null;
            if (includeScreenshot)
            {
                try
                {
                    screenshot = capture.Capture(pid, ScreenshotOutput.BuildTimestampedPath(ObservePrefix), windowTitle);
                }
                catch (TargetNotRespondingException ex)
                {
                    // The step was already run: its journal outweighs the picture of its result.
                    screenshotError = ex.Message;
                }
            }
            var data = new
            {
                processId = pid,
                dryRun = effectiveDryRun,
                action = result,
                change,
                elements,
                truncated = scan.Truncated,
                truncationReason = scan.TruncationReason,
                screenshot,
                // Omitted from the JSON when null.
                screenshotError,
            };
            return JsonSerializer.Serialize(AgentMacroResult.FromBatch("act_and_observe", result, data), JsonOptions.Default);
        });
    }

    private static UiScan Scan(AffordanceScanner scanner, int processId, string? windowTitle, int maxResults)
    {
        IReadOnlyList<UiInteractable> elements = scanner.DescribeWithBudget(
            processId, windowTitle, maxResults, out bool truncated, out string? truncationReason);
        return UiScan.Of(elements, truncated, truncationReason);
    }

    /// <summary>
    /// What a scan read. The two truncation members are null, so absent from the
    /// answer, unless the scan was cut: an empty list alone would pass for a fact.
    /// </summary>
    internal readonly record struct UiScan(
        IReadOnlyList<UiInteractable> Elements, bool? Truncated, string? TruncationReason)
    {
        public static UiScan Of(IReadOnlyList<UiInteractable> elements, bool truncated, string? truncationReason) =>
            truncated ? new(elements, true, truncationReason) : new(elements, null, null);
    }
}
