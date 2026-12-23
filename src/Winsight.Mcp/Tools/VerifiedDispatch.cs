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
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;

namespace Winsight.Mcp.Tools;

/// <summary>What follows a dispatched action: the postcondition is observed, never the action repeated.</summary>
internal sealed class VerifiedDispatch(
    SceneStore store,
    SceneStore.Entry entry,
    Process process,
    SceneElement node,
    SceneAction request,
    CapturedFrame? beforeVisual)
{
    private const int PollIntervalMs = 100;

    // Windows of a dying process disappear shortly before the process is seen to have ended.
    private const int ExitSettleMs = 500;

    private const string VerifiedMessage = "Expected state observed after dispatch.";
    private const string UnconfirmedMessage =
        "Postcondition not established. Observe current state before deciding another action; do not repeat blindly.";
    private const string MenuUnconfirmedMessage =
        "MenuItem activation produced no new window, popup menu, or expanded state within the timeout. " +
        "Win32 custom menubars (such as wui.unibar) often ignore UIA Invoke; retry with click_point on the element bounds.";
    private const string ExitedMessage =
        ProcessExitProbe.ExitedCode + ": the target process ended before the postcondition was established.";
    private const string ExitedGuidance =
        "The target process ended. Call list_windows to see what remains, or launch_app to start it again. Do not repeat the action.";

    private bool _recorded;

    public async Task<string> VerifyAsync(CancellationToken cancellationToken)
    {
        Stopwatch timer = Stopwatch.StartNew();
        object? evidence = null;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Exit() is { } exit) return AfterExit(exit, exception: null);
            (bool passed, object? observed, object? hint) = await EvaluateAsync(cancellationToken).ConfigureAwait(false);
            evidence = observed;
            if (passed) return ConfirmedOrExited(observed, hint, exception: null, request.ObserveAfter);
            await Task.Delay(Math.Min(PollIntervalMs, request.TimeoutMs), cancellationToken).ConfigureAwait(false);
        } while (timer.ElapsedMilliseconds < request.TimeoutMs);
        if (Exit() is { } lateExit) return AfterExit(lateExit, exception: null);
        if (VerifiedSceneTool.IsMenuItemActivation(node, request.Action))
        {
            return Unconfirmed(MenuUnconfirmedMessage, evidence,
                VerifiedSceneTool.BuildMenuItemUnconfirmedHint(node, store.Services.Memory));
        }
        return Unconfirmed(UnconfirmedMessage, evidence,
            AgentFailure.BuildHint("act_verified", "dispatched_unconfirmed", UnconfirmedMessage, store.Services.Memory));
    }

    /// <summary>
    /// An exception after dispatch says nothing about the effect, so the
    /// postcondition is read once before answering.
    /// </summary>
    public async Task<string> AfterExceptionAsync(Exception exception, CancellationToken cancellationToken)
    {
        object evidence = new { exception = exception.Message };
        try
        {
            if (Exit() is { } exit) return AfterExit(exit, exception.Message);
            (bool passed, object? observed, object? hint) = await EvaluateAsync(cancellationToken).ConfigureAwait(false);
            evidence = new { exception = exception.Message, observed = Present(observed, besideDiff: false) };
            if (passed) return ConfirmedOrExited(evidence, hint, exception.Message, observeAfter: false);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException))
        {
            // The first exception is the one to report.
        }
        return Unconfirmed(exception.Message, evidence, hint: null);
    }

    private async Task<(bool Passed, object? Evidence, object? Hint)> EvaluateAsync(CancellationToken cancellationToken)
    {
        if (node.Source != "dom")
        {
            return VerifiedSceneTool.CheckWithHint(store.Services, entry, request.Expect, beforeVisual, node, request.Action);
        }
        (bool passed, object? evidence) = await DomSceneTool.Check(entry, request.Expect, cancellationToken).ConfigureAwait(false);
        return (passed, evidence, null);
    }

    private ProcessExit? Exit() => store.Services.ProbeExit(process, entry.ProcessStart);

    // A process that ended while it was read proves nothing but its own end.
    private string ConfirmedOrExited(object? evidence, object? hint, string? exception, bool observeAfter)
    {
        if (node.Source != "dom" && store.Services.ListWindows(entry.ProcessId).Count == 0)
        {
            process.WaitForExit(ExitSettleMs);
        }
        return Exit() is { } exit ? AfterExit(exit, exception) : Verified(evidence, hint, observeAfter);
    }

    private string AfterExit(ProcessExit exit, string? exception)
    {
        object evidence = new { processExited = true, exitCode = exit.ExitCode, exception };
        // The observation saw the window, or the request was refused before dispatch.
        if (request.Expect.Kind == ExpectationKinds.WindowClosed && exit.ExitCode == 0)
        {
            return Verified(evidence, hint: null, observeAfter: false);
        }
        LoopWarning? loop = store.Services.Memory.RecordFailure(
            "act_verified", ProcessExitProbe.ExitedCode, ExitedMessage, "list_windows");
        return VerifiedSceneTool.Serialize(new VerifiedActionResult(
            "dispatched_unconfirmed", true, false, ExitedMessage, entry.Id, evidence,
            Hint: new { code = ProcessExitProbe.ExitedCode, suggestedTool = "list_windows", guidance = ExitedGuidance, loopWarning = loop },
            Data: new { code = ProcessExitProbe.ExitedCode }));
    }

    private string Verified(object? evidence, object? hint, bool observeAfter)
    {
        if (!_recorded)
        {
            _recorded = true;
            VerifiedStepRecorder.Record(store.Services.Memory, entry, node, request);
        }
        SceneStore.Entry? next = null;
        object? diff = null;
        if (observeAfter && node.Source != "dom" && !process.HasExited)
        {
            next = VerifiedSceneTool.Capture(store, entry.ProcessId, entry.EffectiveFilter);
            diff = Present(
                VerifiedSceneTool.ComputeDiff(
                    VerifiedSceneTool.ObservedBaseline(entry), next.Capture, entry.EffectiveFilter.WindowTitle),
                besideDiff: false);
        }
        return VerifiedSceneTool.Serialize(new VerifiedActionResult(
            "verified", true, true, VerifiedMessage, entry.Id, Present(evidence, besideDiff: diff is not null), NextObservation: next is null ? null : SceneCompactWriter.Shape(next), Diff: diff, Hint: hint));
    }

    private string Unconfirmed(string message, object? evidence, object? hint) =>
        VerifiedSceneTool.Serialize(new VerifiedActionResult(
            "dispatched_unconfirmed", true, false, message, entry.Id, Present(evidence, besideDiff: false), Hint: hint));

    // A compact observation bounds its diffs. Beside a diff, whose references belong to the
    // stored observation, the evidence of the same change keeps its counts only.
    private object? Present(object? evidence, bool besideDiff)
    {
        if (!entry.EffectiveFilter.Compact || evidence is not VerifiedSceneTool.SceneDiff changes) return evidence;
        return besideDiff ? SceneDiffBudget.Count(changes) : SceneDiffBudget.Bound(changes);
    }
}
