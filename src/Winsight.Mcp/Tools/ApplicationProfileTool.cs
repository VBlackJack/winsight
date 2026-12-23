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

[McpServerToolType]
public static class ApplicationProfileTool
{
    [McpServerTool(Name = "save_app_profile", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Explicitly save a reusable recipe for the target executable version and SHA256. 1..20 semantic steps; textParameter names runtime inputs, never store passwords or private text in recipes. Saving does not certify the recipe. dryRun previews without writing. Replaces a profile of the same name.")]
    public static string Save(ApplicationProfiles profiles, SessionTarget target, string name, ProfileStep[] steps,
        int? processId = null, bool dryRun = false) => SaveSteps(profiles, target, name, steps, processId, dryRun, skipped: null);

    private static string SaveSteps(ApplicationProfiles profiles, SessionTarget target, string name, ProfileStep[] steps,
        int? processId, bool dryRun, IReadOnlyList<SkippedStep>? skipped) => ToolSafety.SafeInvoke(toolName: nameof(Save), body: () =>
        {
            if (!target.TryResolve(processId, out int pid, out string error)) return VerifiedSceneTool.Serialize(AgentFailure.TargetRefused(error));
            if (steps is null || steps.Length is < 1 or > 20) return VerifiedSceneTool.Serialize(OperationResult.Failure("Expected 1..20 steps."));
            foreach (ProfileStep step in steps)
            {
                string? invalid = ValidateStep(step);
                if (invalid is not null) return VerifiedSceneTool.Serialize(OperationResult.Failure(invalid));
            }
            (string path, string version, string hash) = ApplicationProfiles.Fingerprint(pid);
            ProfileStep[] stored = steps
                .Select(step => step with { Expect = VerifiedStepRecorder.WithExplicitLocator(step.Expect, step.Target, step.WindowTitle) })
                .ToArray();
            ApplicationProfile profile = new(name, path, version, hash, stored);
            if (!dryRun && !ToolAccessPolicy.IsDryRunEnabled)
            {
                // A later run trusts this file, so nothing is written while the person has stopped Winsight.
                if (UserActivityPolicy.EvaluateStop() is { } stopped) return VerifiedSceneTool.Serialize(UserActivityRefusals.ToResult(stopped));
                profiles.Save(profile);
            }
            return VerifiedSceneTool.Serialize(OperationResult.OkWith(new { dryRun = dryRun || ToolAccessPolicy.IsDryRunEnabled, profile, validated = false, skippedSteps = skipped }));
        });

    [McpServerTool(Name = "run_app_profile", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run a saved recipe with fresh observations and act_verified at every step. Refuses a changed executable/hash/version, missing parameters or ambiguous target. Stops at the first unverified result and never retries. Default dryRun=true returns a plan; use false only for an authorized workflow. Overall verified requires every postcondition; verification applies to this run only.")]
    public static Task<string> Run(ApplicationProfiles profiles, SceneStore store, SessionTarget target,
        string name, Dictionary<string, string>? parameters = null, int? processId = null, bool dryRun = true,
        IProgress<ProgressNotificationValue>? progress = null, CancellationToken cancellationToken = default) => ToolSafety.SafeInvokeAsync(async () =>
        {
            if (!target.TryResolveForInput(processId, out int pid, out string error)) return VerifiedSceneTool.Serialize(AgentFailure.TargetRefused(error));
            ApplicationProfile profile = profiles.Load(name);
            using Process process = Process.GetProcessById(pid);
            long processStart = process.StartTime.ToUniversalTime().Ticks;
            (string path, string version, string hash) = ApplicationProfiles.Fingerprint(pid);
            if (!string.Equals(path, profile.Executable, StringComparison.OrdinalIgnoreCase) || hash != profile.Sha256 || version != profile.Version)
                return VerifiedSceneTool.Serialize(OperationResult.Failure("Profile invalidated: executable path, bytes or version changed. Review and explicitly save a new profile."));
            foreach (ProfileStep step in profile.Steps)
            {
                string? invalid = ValidateStep(step);
                if (invalid is not null) return VerifiedSceneTool.Serialize(OperationResult.Failure(invalid));
                foreach (string? parameter in new[] { step.TextParameter, step.ExpectedParameter })
                {
                    if (parameter is not null && (parameters is null || !parameters.TryGetValue(parameter, out string? supplied) || supplied.Length > 16384))
                        return VerifiedSceneTool.Serialize(OperationResult.Failure("Missing or oversized runtime parameter: " + parameter));
                }
            }
            if (dryRun || ToolAccessPolicy.IsDryRunEnabled) return VerifiedSceneTool.Serialize(OperationResult.OkWith(new { dryRun = true, profile, verified = false }));
            List<JsonElement> results = new();
            using BatchJournal journal = BatchJournal.Begin(
                store.Services.Memory, "run_app_profile", pid, profile.Steps.Count, cancellationToken);
            for (int stepIndex = 0; stepIndex < profile.Steps.Count; stepIndex++)
            {
                ProfileStep step = profile.Steps[stepIndex];
                cancellationToken.ThrowIfCancellationRequested();
                journal.Starting(stepIndex);
                progress?.Report(new ProgressNotificationValue
                {
                    Progress = stepIndex,
                    Total = profile.Steps.Count,
                    Message = $"Profile '{name}' step {stepIndex + 1}/{profile.Steps.Count}: {step.Action}",
                });
                if (process.HasExited) return Exited(journal, stepIndex, step.Action, results);
                StepResolution resolution;
                try
                {
                    resolution = StepResolution.Resolve(store, pid, step.Target, step.WindowTitle, step.Expect.Kind);
                }
                catch (Exception) when (store.Services.ProbeExit(process, processStart) is not null)
                {
                    return Exited(journal, stepIndex, step.Action, results);
                }
                SceneStore.Entry scene = resolution.Scene;
                if (scene.ProcessStart != processStart)
                {
                    journal.Block(stepIndex, step.Action, "blocked");
                    return VerifiedSceneTool.Serialize(new { status = "blocked", verified = false, message = "Profile process was replaced.", results });
                }
                if (resolution.Refusal is { } refusal)
                {
                    journal.Block(stepIndex, step.Action, "blocked");
                    return VerifiedSceneTool.Serialize(new
                    {
                        status = "blocked",
                        verified = false,
                        message = "Target is ambiguous, missing or scene truncated.",
                        completed = results.Count,
                        results,
                        data = refusal,
                        recovery = VerifiedSceneTool.TryCapture(store, pid, step.WindowTitle),
                    });
                }
                string? text = step.TextParameter is null ? null : parameters![step.TextParameter];
                SceneExpectation expect = step.ExpectedParameter is null
                    ? step.Expect
                    : step.Expect with { Expected = parameters![step.ExpectedParameter] };
                // A supplied text may not reach a later profile; a supplied state is no text.
                if (step.ExpectedParameter is not null && step.Expect.Kind is not (ExpectationKinds.Selected or
                    ExpectationKinds.Toggle or ExpectationKinds.Focused or ExpectationKinds.Visible))
                {
                    store.Services.Memory.RememberTypedText(pid, expect.Expected!);
                }
                SceneAction request = new(scene.Id, resolution.Matches[0].Ref, step.Action, expect, Text: text, ItemName: step.ItemName,
                    // The profile run takes its own recovery observation.
                    Recover: false);
                string output = await VerifiedSceneTool.Execute(store, request, cancellationToken).ConfigureAwait(false);
                using JsonDocument document = JsonDocument.Parse(output);
                results.Add(document.RootElement.Clone());
                bool verified = document.RootElement.GetProperty("verified").GetBoolean();
                journal.Add(stepIndex, step.Action, verified, verified ? null : BatchJournal.CodeOfUnverified(document.RootElement));
                // Execute reports a cancellation as a status, so it has to be read here.
                // A verified step was not interrupted, and after the last one the batch is complete.
                if (cancellationToken.IsCancellationRequested && (!verified || stepIndex < profile.Steps.Count - 1))
                {
                    journal.Cancel(verified ? null : stepIndex);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (!verified)
                {
                    journal.Fail(stepIndex);
                    object? recovery = VerifiedSceneTool.WithholdsRecovery(BatchJournal.CodeOfUnverified(document.RootElement))
                        ? null
                        : VerifiedSceneTool.TryCapture(store, pid, step.WindowTitle);
                    return VerifiedSceneTool.Serialize(new { status = "stopped", verified = false, completed = results.Count - 1, results, recovery });
                }
            }
            journal.Complete();
            progress?.Report(new ProgressNotificationValue
            {
                Progress = profile.Steps.Count,
                Total = profile.Steps.Count,
                Message = $"Profile '{name}' completed ({profile.Steps.Count}/{profile.Steps.Count}).",
            });
            return VerifiedSceneTool.Serialize(new { status = "verified", verified = true, completed = results.Count, results });
        }, cancellationToken: cancellationToken);

    [McpServerTool(Name = "list_app_profiles", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("List saved version-pinned application profiles (name, executable, version, SHA256, step count) so an agent can discover and reuse verified workflows across sessions.")]
    public static string List(ApplicationProfiles profiles) => ToolSafety.SafeInvoke(() =>
        VerifiedSceneTool.Serialize(OperationResult.OkWith(profiles.List())));

    [McpServerTool(Name = "save_verified_history_as_profile", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Promote the verified strict act_verified steps recorded during this session for the target process into a version-pinned application profile in one call. " +
                 "Text inputs are automatically parameterized as text_N (never stored in plain text), and a step whose expectation quotes a typed text is left out and listed in skippedSteps. Set dryRun=true to preview the generated steps before saving.")]
    public static string SaveVerifiedHistory(
        ApplicationProfiles profiles,
        SessionTarget target,
        SessionMemory memory,
        [Description("Profile name (1..64 ASCII letters, digits, underscores or hyphens).")]
        string name,
        [Description("Target process id. Optional; falls back to set_target.")]
        int? processId = null,
        [Description("Preview the generated profile without writing to disk.")]
        bool dryRun = false) => ToolSafety.SafeInvoke(() =>
        {
            if (!target.TryResolve(processId, out int pid, out string error)) return VerifiedSceneTool.Serialize(AgentFailure.TargetRefused(error));
            IReadOnlyList<ProfileStep> recorded = memory.GetVerifiedSteps(pid);
            IReadOnlyList<SkippedStep> skipped = memory.GetSkippedSteps(pid);
            IReadOnlyList<SkippedStep>? reported = skipped.Count > 0 ? skipped : null;
            if (recorded.Count == 0)
            {
                string message = $"No verified strict UIA steps have been recorded for process {pid} in this session.";
                return VerifiedSceneTool.Serialize(reported is null
                    ? OperationResult.Failure(message)
                    : OperationResult.FailureWith(message, new { skippedSteps = reported }));
            }
            return SaveSteps(profiles, target, name, recorded.ToArray(), pid, dryRun, reported);
        });

    [McpServerTool(Name = "delete_app_profile", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Delete a saved application profile by name. Returns deleted=true when a file was removed or deleted=false if it did not exist.")]
    public static string Delete(ApplicationProfiles profiles, string name) => ToolSafety.SafeInvoke(() =>
    {
        if (ToolAccessPolicy.GuardMutation("delete_app_profile", new { name }) is { } gated)
        {
            return VerifiedSceneTool.Serialize(gated);
        }

        bool deleted = profiles.Delete(name);
        return VerifiedSceneTool.Serialize(OperationResult.OkWith(new { name, deleted }));
    });

    private static string Exited(BatchJournal journal, int index, string action, List<JsonElement> results)
    {
        journal.Block(index, action, "blocked");
        return VerifiedSceneTool.Serialize(new
        {
            status = "blocked",
            verified = false,
            message = "Profile process exited.",
            completed = results.Count,
            results,
        });
    }

    private static string? ValidateStep(ProfileStep step)
    {
        if (step is null || step.Target is null || step.Expect is null) return "Step target and expectation are required.";
        if (step.Expect.Kind is "any_change" or "visual_change") return "Saved profiles require a strict deterministic expectation (any_change and visual_change are exploratory only).";
        if (step.Target.Index is not null || step.Target.ClassName is not null || step.Target.NameContains is not null || step.Target.DescendantText is not null ||
            (string.IsNullOrEmpty(step.Target.AutomationId) && string.IsNullOrEmpty(step.Target.Name))) return "Profile target requires an exact AutomationId or Name; only ControlType may supplement it.";
        if (step.Action is not ("activate" or "set_value" or "select" or "select_item" or "expand" or "collapse" or "scroll_into_view" or "focus" or "right_click" or "double_click")) return "Unsupported profile action.";
        if (step.Action == "set_value" && string.IsNullOrWhiteSpace(step.TextParameter)) return "set_value requires a runtime textParameter.";
        SceneExpectation expect = step.ExpectedParameter is not null && step.Expect.Expected is null
            ? step.Expect with { Expected = ExpectationKinds.Placeholder(step.Expect.Kind) }
            : step.Expect;
        return VerifiedSceneTool.Validate(new SceneAction("preview", "preview", step.Action, expect, Text: "preview", ItemName: step.ItemName));
    }
}
