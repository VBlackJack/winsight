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
using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.UserActivity;

namespace Winsight.Mcp.Tools;

public sealed record VerifiedBatchStep(
    ElementLocator Target,
    string Action,
    SceneExpectation Expect,
    string? Text = null,
    string? ItemName = null,
    string? WindowTitle = null,
    int TimeoutMs = 3000);

[McpServerToolType]
public static class VerifiedBatchTool
{
    private const int MaxBatchSteps = 20;

    [McpServerTool(Name = "run_verified_steps", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run 1..20 semantic steps in a single round-trip with fresh observe_scene + act_verified at every step. " +
                 "Use this for multi-field forms or wizards instead of one act_verified call per field. " +
                 "Stops immediately at the first unverified, stale, or blocked step (never retries blindly) and returns a fresh recovery observation. " +
                 "On full success returns verified=true and a fresh nextObservation. Emits MCP progress notifications between steps when requested.")]
    public static Task<string> RunVerifiedSteps(
        SceneStore store,
        SessionTarget target,
        [Description("Ordered semantic steps (1..20), each with exact Target locator, Action, Expect postcondition (without a locator it checks the target), and optional Text/ItemName/WindowTitle/TimeoutMs.")]
        VerifiedBatchStep[] steps,
        [Description("Target process id. Optional; falls back to set_target.")]
        int? processId = null,
        [Description("Validate all steps without dispatching any input.")]
        bool dryRun = false,
        [Description("Only allow background-safe UIA patterns (no focus/mouse/keyboard stealing); runs while a person is active, never while the session is locked.")]
        bool backgroundOnly = false,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken cancellationToken = default)
        => ToolSafety.SafeInvokeAsync(async () =>
        {
            if (!target.TryResolveForInput(processId, out int pid, out string targetError))
            {
                return VerifiedSceneTool.Serialize(AgentFailure.TargetRefused(targetError, () => AgentFailure.Repairable(
                    "missing_target", targetError, "target_resolution", "set_target",
                    new { processId = "<target process id>" })));
            }
            if (steps is null || steps.Length is < 1 or > MaxBatchSteps)
            {
                return VerifiedSceneTool.Serialize(OperationResult.Failure($"Expected 1..{MaxBatchSteps} steps."));
            }

            for (int i = 0; i < steps.Length; i++)
            {
                string? invalid = ValidateStep(steps[i]);
                if (invalid is not null)
                {
                    return VerifiedSceneTool.Serialize(new
                    {
                        status = "blocked",
                        verified = false,
                        failedAtIndex = i,
                        message = $"Step {i}: {invalid}",
                    });
                }
            }

            if (dryRun || ToolAccessPolicy.IsDryRunEnabled)
            {
                return VerifiedSceneTool.Serialize(new
                {
                    status = "preview",
                    dryRun = true,
                    verified = false,
                    total = steps.Length,
                    steps,
                });
            }

            if (store.Services.EvaluateSessionLock() is { } sessionLocked)
            {
                return VerifiedSceneTool.Serialize(UserActivityRefusals.ToResult(sessionLocked));
            }
            if (!backgroundOnly && store.Services.EvaluateYield() is { } userActive)
            {
                OperationResult refused = UserActivityRefusals.ToResult(userActive);
                return VerifiedSceneTool.Serialize(new
                {
                    status = "blocked",
                    verified = false,
                    message = refused.Error,
                    hint = AgentFailure.BuildHint("run_verified_steps", "blocked", refused.Error!, store.Services.Memory),
                    data = refused.Data,
                });
            }

            using Process process = Process.GetProcessById(pid);
            long processStart = process.StartTime.ToUniversalTime().Ticks;
            List<JsonElement> results = new();
            using BatchJournal journal = BatchJournal.Begin(
                store.Services.Memory, "run_verified_steps", pid, steps.Length, cancellationToken);

            for (int i = 0; i < steps.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                VerifiedBatchStep step = steps[i];
                journal.Starting(i);
                progress?.Report(new ProgressNotificationValue
                {
                    Progress = i,
                    Total = steps.Length,
                    Message = $"Step {i + 1}/{steps.Length}: {step.Action}",
                });

                if (process.HasExited) return Exited(journal, i, step.Action, results);

                StepResolution resolution;
                try
                {
                    resolution = StepResolution.Resolve(store, pid, step.Target, step.WindowTitle, step.Expect.Kind);
                }
                catch (Exception) when (store.Services.ProbeExit(process, processStart) is not null)
                {
                    return Exited(journal, i, step.Action, results);
                }
                SceneStore.Entry scene = resolution.Scene;
                if (scene.ProcessStart != processStart)
                {
                    journal.Block(i, step.Action, "stale");
                    return VerifiedSceneTool.Serialize(new
                    {
                        status = "stale",
                        verified = false,
                        completed = results.Count,
                        failedAtIndex = i,
                        message = "Target process was replaced.",
                        results,
                    });
                }

                if (resolution.Refusal is { } refusal)
                {
                    string reason = refusal.Code switch
                    {
                        StepResolution.IncompleteCode => "Scene truncated before resolving step target.",
                        StepResolution.NotFoundCode => "Step target was not found in live scene.",
                        _ => $"Step target matched {resolution.Matches.Count} elements (ambiguous).",
                    };
                    journal.Block(i, step.Action, "blocked");
                    return VerifiedSceneTool.Serialize(new
                    {
                        status = "blocked",
                        verified = false,
                        completed = results.Count,
                        failedAtIndex = i,
                        message = reason,
                        results,
                        recovery = VerifiedSceneTool.TryCapture(store, pid, step.WindowTitle),
                        hint = AgentFailure.BuildHint("run_verified_steps", "blocked", reason, store.Services.Memory),
                        data = refusal,
                    });
                }

                SceneAction action = new(
                    scene.Id,
                    resolution.Matches[0].Ref,
                    step.Action,
                    step.Expect,
                    Text: step.Text,
                    ItemName: step.ItemName,
                    TimeoutMs: step.TimeoutMs,
                    BackgroundOnly: backgroundOnly,
                    // The batch takes its own recovery observation.
                    Recover: false);
                string output = await VerifiedSceneTool.Execute(store, action, cancellationToken).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(output);
                results.Add(doc.RootElement.Clone());

                bool verified = doc.RootElement.GetProperty("verified").GetBoolean();
                journal.Add(i, step.Action, verified, verified ? null : BatchJournal.CodeOfUnverified(doc.RootElement));
                // Execute reports a cancellation as a status, so it has to be read here.
                // A verified step was not interrupted, and after the last one the batch is complete.
                if (cancellationToken.IsCancellationRequested && (!verified || i < steps.Length - 1))
                {
                    journal.Cancel(verified ? null : i);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (!verified)
                {
                    journal.Fail(i);
                    object? recovery = VerifiedSceneTool.WithholdsRecovery(BatchJournal.CodeOfUnverified(doc.RootElement))
                        ? null
                        : VerifiedSceneTool.TryCapture(store, pid, step.WindowTitle);
                    return VerifiedSceneTool.Serialize(new
                    {
                        status = "stopped",
                        verified = false,
                        completed = results.Count - 1,
                        failedAtIndex = i,
                        results,
                        recovery,
                    });
                }
            }

            journal.Complete();
            progress?.Report(new ProgressNotificationValue
            {
                Progress = steps.Length,
                Total = steps.Length,
                Message = $"Completed {steps.Length}/{steps.Length} verified steps.",
            });

            object? nextObservation = VerifiedSceneTool.TryCapture(store, pid, steps[^1].WindowTitle);
            return VerifiedSceneTool.Serialize(new
            {
                status = "verified",
                verified = true,
                completed = results.Count,
                total = steps.Length,
                results,
                nextObservation,
            });
        }, cancellationToken: cancellationToken);

    private static string Exited(BatchJournal journal, int index, string action, List<JsonElement> results)
    {
        journal.Block(index, action, "blocked");
        return VerifiedSceneTool.Serialize(new
        {
            status = "blocked",
            verified = false,
            completed = results.Count,
            failedAtIndex = index,
            message = "Target process exited during verified batch.",
            results,
        });
    }

    internal static string? ValidateStep(VerifiedBatchStep step)
    {
        if (step is null || step.Target is null || step.Expect is null) return "Target and expect are required.";
        if (step.Target.Index is not null || step.Target.ClassName is not null || step.Target.NameContains is not null || step.Target.DescendantText is not null ||
            (string.IsNullOrEmpty(step.Target.AutomationId) && string.IsNullOrEmpty(step.Target.Name)))
        {
            return "Step target requires an exact AutomationId or Name (optional ControlType only).";
        }
        if (step.Action is not ("activate" or "set_value" or "select" or "select_item" or "expand" or "collapse" or "scroll_into_view" or "focus" or "right_click" or "double_click"))
        {
            return "Unsupported verified batch action.";
        }
        return VerifiedSceneTool.Validate(new SceneAction("preview", "preview", step.Action, step.Expect, Text: step.Text, ItemName: step.ItemName, TimeoutMs: step.TimeoutMs));
    }
}
