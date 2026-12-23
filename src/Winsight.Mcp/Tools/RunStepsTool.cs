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
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.Orchestration;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

[McpServerToolType]
public static class RunStepsTool
{
    private const string ScreenshotAction = "screenshot";
    private const string ScreenshotPrefix = "screenshot-";
    private const string ReplayAmbiguousCode = "replay_target_ambiguous";
    private const string RunToolName = "run_steps";
    private const string ReplayToolName = "replay_steps";

    [McpServerTool(Name = "run_steps", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run a sequence of UI steps in a single call, instead of one round trip per action. " +
                 "Each step has an 'action' plus that action's fields; the shared locator fields " +
                 "(automationId, name, className, controlType, nameContains, index, descendantText, " +
                 "windowTitle) work like click_element. Actions: " +
                 "'click' (clickStyle), " +
                 "'click_point' (x, y, clickStyle, coordinateSpace, allowOutOfWindow, focusWindow, settleMs), " +
                 "'scroll_point' (x, y, delta in wheel notches, horizontal, plus the click_point fields), " +
                 "'hover_point' (x, y, holdMs, plus the click_point fields); those three point steps take " +
                 "captureId (x, y are then pixels of that scaled or cropped capture), " +
                 "'type' (text, focusWindow), " +
                 "'type_keys' (text, mode keys|paste, restoreDelayMs, windowTitle) for windows without a UIA " +
                 "element to type into, " +
                 "'key_chord' (chord), " +
                 "'select' (itemName), " +
                 "'hover' (expectedTooltipText, timeoutMs), " +
                 "'wait' (condition, expectedValue, timeoutMs, pollIntervalMs, stableForMs, expectedCount, childControlType), the sync " +
                 "primitive, " +
                 "'wait_visual_change' (region, threshold, localThreshold, timeoutMs, pollIntervalMs) and " +
                 "'wait_visual_stable' (also stableComparisons) for windows without UIA; a wait_visual_change " +
                 "right after an action compares against a capture taken before that action, " +
                 "'assert' (operator, expectedValue), an immediate pass/fail check that fails the step " +
                 "with expected-vs-actual detail (operators like equals/contains/greater_than/checked/" +
                 "enabled; see assert_element; operator text_visible reads expectedValue with OCR, in " +
                 "region when given), " +
                 "'get_state' (reads an element's state as an oracle), " +
                 "'screenshot' (outputPath optional; a timestamped default is used when omitted; scale and " +
                 "region shrink it and return a captureId for a later call, not for this batch). " +
                 "Screenshot steps also come back as images after the journal (at most the last 4; " +
                 "includeImages=false leaves them out). " +
                 "Set processId per step, or rely on the batch-level processId default. With " +
                 "stopOnError=true (default) the run stops at the first failing step. Returns a journal: " +
                 "{ success, completed, total, failedAtIndex, steps:[{ index, action, label, success, " +
                 "error, data }] }. Use 'label' on a step to tag it in the journal. Set " +
                 "captureExceptions=true to attach, in 'exceptions', the exceptions the target process " +
                 "threw during the batch (a causal oracle; requires the batch-level processId). Does not " +
                 "launch or close apps; use launch_app/close_app around the batch. After a cancelled or lost call, " +
                 "get_agent_state gives memory.lastBatch, the steps that ran. Set dryRun=true " +
                 "to validate and journal mutating steps without clicking/typing. On a shared desktop the batch " +
                 "stops with foreground_changed (and foregroundChanged=true) before a step that would touch the " +
                 "screen if the foreground moved to a window the batch did not open; steps fail with user_active " +
                 "when WINSIGHT_YIELD_TO_USER_MS is set and a person used the desktop more recently than that.")]
    public static CallToolResult RunStepsWithImages(
        StepRunner runner,
        DiagnosticsObserver diagnostics,
        SessionTarget target,
        [Description("Ordered steps to execute. Each is an object with 'action' and that action's fields.")]
        IReadOnlyList<BatchStep> steps,
        [Description("Default process id for steps that omit their own processId. Falls back to the session default set by set_target.")]
        int? processId = null,
        [Description("Stop at the first failing step (default true). When false, every step runs and all outcomes are reported.")]
        bool stopOnError = true,
        [Description("Capture the exceptions the target process throws during the batch (caught ones " +
                     "included) and attach them in 'exceptions'. Requires the batch-level processId.")]
        bool captureExceptions = false,
        [Description("Optional total budget in milliseconds for the whole batch. When the elapsed time " +
                     "reaches it before a step, the run stops and the result is flagged timedOut.")]
        int? maxDurationMs = null,
        [Description("When true, mutating steps are journaled but not executed. Also enabled globally by WINSIGHT_DRY_RUN.")]
        bool dryRun = false,
        [Description("When true, write a replay JSON artifact even when WINSIGHT_TRACE is disabled.")]
        bool traceRun = false,
        [Description("Stop before a screen-changing step when the foreground moved to a window outside the " +
                     "batch's processes since the previous one (someone took the screen). Default true.")]
        bool stopOnForegroundChange = true,
        [Description("Return the screenshots of screenshot steps as images after the journal (default true).")]
        bool includeImages = true,
        SessionMemory? memory = null,
        CancellationToken cancellationToken = default)
    {
        BatchResult? completed = null;
        string journal = RunGuarded(
            runner, diagnostics, target, steps, processId, stopOnError, captureExceptions,
            maxDurationMs, dryRun, traceRun, stopOnForegroundChange, memory, result => completed = result,
            cancellationToken);
        return BatchImages.ToResult(journal, completed, includeImages);
    }

    /// <summary>run_steps as text only: the JSON journal, without the screenshots.</summary>
    public static string RunSteps(
        StepRunner runner,
        DiagnosticsObserver diagnostics,
        SessionTarget target,
        IReadOnlyList<BatchStep> steps,
        int? processId = null,
        bool stopOnError = true,
        bool captureExceptions = false,
        int? maxDurationMs = null,
        bool dryRun = false,
        bool traceRun = false,
        bool stopOnForegroundChange = true,
        SessionMemory? memory = null,
        CancellationToken cancellationToken = default) =>
        RunGuarded(
            runner, diagnostics, target, steps, processId, stopOnError, captureExceptions,
            maxDurationMs, dryRun, traceRun, stopOnForegroundChange, memory, onCompleted: null,
            cancellationToken);

    private static string RunGuarded(
        StepRunner runner,
        DiagnosticsObserver diagnostics,
        SessionTarget target,
        IReadOnlyList<BatchStep> steps,
        int? processId,
        bool stopOnError,
        bool captureExceptions,
        int? maxDurationMs,
        bool dryRun,
        bool traceRun,
        bool stopOnForegroundChange,
        SessionMemory? memory,
        Action<BatchResult>? onCompleted,
        CancellationToken cancellationToken) =>
        ToolSafety.SafeInvoke(
            () => RunBatch(
                RunToolName, runner, diagnostics, target, steps, processId, stopOnError, captureExceptions,
                maxDurationMs, dryRun, traceRun, stopOnForegroundChange, memory, cancellationToken, onCompleted),
            // The trace keeps naming the call after the tool's text method.
            toolName: nameof(RunSteps),
            cancellationToken: cancellationToken);

    [McpServerTool(Name = "replay_steps", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Replay a run_steps trace artifact. By default this is a dry run, so it validates and " +
                 "journals the recorded mutating steps without clicking or typing. Pass dryRun=false " +
                 "only when you intentionally want to execute the recorded actions again.")]
    public static string ReplaySteps(
        StepRunner runner,
        DiagnosticsObserver diagnostics,
        SessionTarget target,
        [Description("Path to a run_steps replay JSON artifact written by traceRun=true or WINSIGHT_TRACE.")]
        string tracePath,
        [Description("Optional process id override. When omitted, uses the trace's original default process id, then the session target.")]
        int? processId = null,
        [Description("Keep true for safe inspection; set false to re-execute mutating actions.")]
        bool dryRun = true,
        SessionMemory? memory = null,
        CancellationToken cancellationToken = default)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            if (string.IsNullOrWhiteSpace(tracePath))
            {
                return JsonSerializer.Serialize(
                    OperationResult.Failure("tracePath is required."),
                    JsonOptions.Default);
            }
            if (!TraceRecorder.IsAllowedReplayPath(tracePath, out string fullPath, out string pathError))
            {
                return JsonSerializer.Serialize(
                    OperationResult.Failure(pathError),
                    JsonOptions.Default);
            }
            if (!File.Exists(fullPath))
            {
                return JsonSerializer.Serialize(
                    OperationResult.Failure($"Replay file not found: {fullPath}"),
                    JsonOptions.Default);
            }

            BatchReplay? replay = JsonSerializer.Deserialize<BatchReplay>(
                File.ReadAllText(fullPath),
                JsonOptions.Default);
            if (replay is null)
            {
                return JsonSerializer.Serialize(
                    OperationResult.Failure($"Replay file is empty or invalid: {fullPath}"),
                    JsonOptions.Default);
            }

            IReadOnlyList<BatchStep> steps = replay.Steps;
            if (processId is int replacement &&
                !TryRemapSteps(replay, replacement, out steps, out OperationResult refusal))
            {
                return JsonSerializer.Serialize(refusal, JsonOptions.Default);
            }
            int? effectiveProcessId = processId ?? replay.DefaultProcessId ?? target.ProcessId;
            return RunBatch(
                ReplayToolName,
                runner,
                diagnostics,
                target,
                steps,
                effectiveProcessId,
                replay.StopOnError,
                captureExceptions: false,
                maxDurationMs: replay.MaxDurationMs,
                dryRun: dryRun,
                traceRun: true,
                stopOnForegroundChange: true,
                memory,
                cancellationToken);
        }, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// The body of run_steps and replay_steps. <paramref name="toolName"/> is the
    /// one the client called, which the journal names.
    /// </summary>
    private static string RunBatch(
        string toolName,
        StepRunner runner,
        DiagnosticsObserver diagnostics,
        SessionTarget target,
        IReadOnlyList<BatchStep> steps,
        int? processId,
        bool stopOnError,
        bool captureExceptions,
        int? maxDurationMs,
        bool dryRun,
        bool traceRun,
        bool stopOnForegroundChange,
        SessionMemory? memory,
        CancellationToken cancellationToken,
        Action<BatchResult>? onCompleted = null)
    {
        if (steps is null || steps.Count == 0)
        {
            return JsonSerializer.Serialize(
                OperationResult.Failure("steps is required and must contain at least one step."),
                JsonOptions.Default);
        }
        // The batch process id falls back to the session default; per-step
        // processId still overrides it inside the runner.
        int? effectiveProcessId = processId ?? target.ProcessId;
        // A step left without a process because the target's id was reused says so.
        if (effectiveProcessId is null && steps.Any(step => step.ProcessId is null) &&
            !target.TryResolve(null, out _, out string missing) &&
            missing.StartsWith(SessionTarget.ReplacedCode + ":", StringComparison.Ordinal))
        {
            return JsonSerializer.Serialize(AgentFailure.TargetRefused(missing), JsonOptions.Default);
        }
        if (!ValidateBatchPolicy(steps, effectiveProcessId, out string policyError))
        {
            return JsonSerializer.Serialize(AgentFailure.TargetRefused(policyError), JsonOptions.Default);
        }
        if (captureExceptions && effectiveProcessId is null)
        {
            return JsonSerializer.Serialize(
                OperationResult.Failure(
                    "captureExceptions requires a process id (pass processId or call set_target); " +
                    "the exception session targets one process."),
                JsonOptions.Default);
        }

        bool effectiveDryRun = dryRun || ToolAccessPolicy.IsDryRunEnabled;
        int? budgetMs = maxDurationMs ?? CallCapPolicy.CapMs;

        // Fill a default capture path for screenshot steps that omit one, so
        // the engine layer stays free of the output-directory convention.
        // Dry-run still reports the path it would use, but does not prune or
        // write captures.
        List<BatchStep> prepared = steps
            .Select(step =>
                string.Equals(step.Action?.Trim(), ScreenshotAction, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrEmpty(step.OutputPath)
                    ? step with
                    {
                        OutputPath = ScreenshotOutput.BuildTimestampedPath(
                            ScreenshotPrefix,
                            pruneOldCaptures: !effectiveDryRun),
                    }
                    : step)
            .ToList();

        if (!effectiveDryRun)
        {
            TypedSteps.Remember(memory, prepared, effectiveProcessId);
        }

        BatchJournal? journal = null;
        string? tracePath = null;

        // Journals next to the run, so that a failure while closing the
        // exception session cannot lose what ran.
        BatchResult RunAndRecord()
        {
            if (!effectiveDryRun && memory is not null)
            {
                journal = BatchJournal.Begin(memory, toolName, effectiveProcessId, prepared.Count, cancellationToken);
            }
            try
            {
                BatchResult run = runner.Run(
                    prepared,
                    effectiveProcessId,
                    stopOnError,
                    budgetMs,
                    effectiveDryRun,
                    stopOnForegroundChange,
                    journal,
                    ToolAccessPolicy.BatchGuard,
                    cancellationToken);
                journal?.Record(run);
                return run;
            }
            catch (BatchCanceledException cancelled)
            {
                journal?.Record(cancelled.Partial, cancelled.InterruptedAtIndex);
                throw;
            }
        }

        void WriteReplay(BatchResult written)
        {
            var replay = new BatchReplay(
                DateTime.UtcNow,
                prepared,
                effectiveProcessId,
                stopOnError,
                maxDurationMs,
                written with { DryRun = effectiveDryRun });
            string? path = TraceRecorder.WriteReplay(replay, traceRun);
            if (!string.IsNullOrEmpty(path))
            {
                tracePath = path;
                journal?.AttachTrace(path);
            }
        }

        BatchResult result;
        try
        {
            if (captureExceptions)
            {
                BatchResult? batch = null;
                IReadOnlyList<DiagnosticEvent> exceptions = diagnostics.CaptureExceptionsDuring(
                    effectiveProcessId!.Value,
                    () => batch = RunAndRecord());
                result = batch! with { Exceptions = exceptions };
            }
            else
            {
                result = RunAndRecord();
            }
        }
        catch (BatchCanceledException cancelled)
        {
            WriteReplay(cancelled.Partial);
            throw;
        }
        finally
        {
            journal?.Dispose();
        }

        result = result with { DryRun = effectiveDryRun };
        WriteReplay(result);
        if (tracePath is not null)
        {
            result = result with { TracePath = tracePath };
        }

        onCompleted?.Invoke(result);
        return JsonSerializer.Serialize(result, JsonOptions.Default);
    }

    /// <summary>
    /// Point the steps that targeted the recorded process at <paramref name="processId"/>.
    /// Steps recorded for other processes keep theirs; without a recorded default,
    /// several recorded processes cannot be told apart and the replay is refused.
    /// </summary>
    internal static bool TryRemapSteps(
        BatchReplay replay, int processId, out IReadOnlyList<BatchStep> steps, out OperationResult refusal)
    {
        steps = replay.Steps;
        refusal = null!;
        int? recorded = replay.DefaultProcessId;
        if (recorded is null)
        {
            int[] distinct = replay.Steps.Select(step => step.ProcessId).OfType<int>().Distinct().ToArray();
            if (distinct.Length > 1)
            {
                refusal = OperationResult.FailureWith(
                    $"{ReplayAmbiguousCode}: the trace targets processes {string.Join(", ", distinct)} with no " +
                    "default, so processId cannot say which one to replace. Omit processId.",
                    new { code = ReplayAmbiguousCode, processIds = distinct });
                return false;
            }
            recorded = distinct.Length == 1 ? distinct[0] : null;
        }
        steps = replay.Steps
            .Select(step => recorded is int old && step.ProcessId == old ? step with { ProcessId = processId } : step)
            .ToList();
        return true;
    }

    private static bool ValidateBatchPolicy(
        IReadOnlyList<BatchStep> steps,
        int? defaultProcessId,
        out string error)
    {
        foreach (BatchStep step in steps)
        {
            int? pid = step.ProcessId ?? defaultProcessId;
            if (pid is not int processId)
            {
                continue;
            }
            bool authorized = StepRunner.IsScreenStep(step.Action)
                ? ToolAccessPolicy.TryAuthorizeInput(processId, out error)
                : ToolAccessPolicy.TryAuthorizeProcess(processId, out error);
            if (!authorized)
            {
                return false;
            }
        }

        error = string.Empty;
        return true;
    }
}
