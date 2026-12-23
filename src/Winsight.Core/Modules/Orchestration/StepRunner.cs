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
using System.Drawing;
using System.Globalization;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Clipboard;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Winsight.Core.Modules.Ocr;
using Winsight.Core.Modules.VisualRegression;

namespace Winsight.Core.Modules.Orchestration;

/// <summary>
/// Runs a sequence of <see cref="BatchStep"/>s in one call, dispatching each to the
/// same primitives the individual MCP tools use, so a whole scenario (drive,
/// synchronize, assert, capture) costs a single round trip instead of one per
/// action. Each step is isolated: an exception becomes that step's failure
/// rather than tearing down the batch.
/// </summary>
public sealed class StepRunner
{
    private const string ScreenshotMissingPath =
        "screenshot step requires outputPath (the run_steps tool fills a default when omitted).";

    private readonly ActionInvoker _invoker;
    private readonly ElementStateReader _stateReader;
    private readonly WindowCapture _capture;
    private readonly IForegroundReader _foreground;
    private readonly IStepWaits _waits;
    private readonly Func<SessionLockRefusal?> _sessionLock;
    private readonly Func<YieldRefusal?> _yield;
    private readonly VisualTextReader _text;
    private readonly CaptureStore? _captures;

    internal CaptureStore? Captures => _captures;

    public StepRunner(
        ActionInvoker invoker,
        ElementWaiter waiter,
        ElementStateReader stateReader,
        WindowCapture capture,
        CaptureStore? captures = null)
        : this(invoker, waiter, stateReader, capture, NativeForegroundReader.Instance, captures: captures)
    {
    }

    internal StepRunner(
        ActionInvoker invoker,
        ElementWaiter waiter,
        ElementStateReader stateReader,
        WindowCapture capture,
        IForegroundReader foreground,
        IStepWaits? waits = null,
        Func<SessionLockRefusal?>? sessionLock = null,
        Func<YieldRefusal?>? yield = null,
        CaptureStore? captures = null)
    {
        _sessionLock = sessionLock ?? UserActivityPolicy.EvaluateSessionLock;
        _yield = yield ?? UserActivityPolicy.EvaluateYield;
        _invoker = invoker;
        _stateReader = stateReader;
        _capture = capture;
        _captures = captures;
        _foreground = foreground;
        _waits = waits ?? new LiveStepWaits(invoker, waiter, capture, new VisualWaiter(capture, new VisualDiffer()));
        _text = new VisualTextReader(capture);
    }

    /// <summary>
    /// Execute the steps in order. <paramref name="defaultProcessId"/> applies
    /// to steps that omit their own <see cref="BatchStep.ProcessId"/>. When
    /// <paramref name="stopOnError"/> is true, the run stops at the first failing
    /// step; otherwise it runs them all and reports every outcome. When
    /// <paramref name="maxDurationMs"/> is set, the run stops before a step once
    /// the elapsed time reaches the budget, marking the result timed out. When
    /// <paramref name="stopOnForegroundChange"/> is true, the run stops before a
    /// screen-changing step if the foreground moved to a window the batch did
    /// not cause (see <see cref="ForegroundGuard"/>), whatever
    /// <paramref name="stopOnError"/> says. A waiting step is shortened to what
    /// remains of <paramref name="maxDurationMs"/>. Once
    /// <paramref name="cancellationToken"/> fires, no further step starts and
    /// <see cref="BatchCanceledException"/> is thrown with the journal of what
    /// ran; input already sent stays.
    /// </summary>
    public BatchResult Run(
        IReadOnlyList<BatchStep> steps,
        int? defaultProcessId,
        bool stopOnError,
        int? maxDurationMs = null,
        bool dryRun = false,
        bool stopOnForegroundChange = true,
        CancellationToken cancellationToken = default) =>
        Run(steps, defaultProcessId, stopOnError, maxDurationMs, dryRun, stopOnForegroundChange,
            observer: null, cancellationToken);

    /// <summary>The same run, telling <paramref name="observer"/> about each step as it goes.</summary>
    public BatchResult Run(
        IReadOnlyList<BatchStep> steps,
        int? defaultProcessId,
        bool stopOnError,
        int? maxDurationMs,
        bool dryRun,
        bool stopOnForegroundChange,
        IStepObserver? observer,
        CancellationToken cancellationToken) =>
        Run(steps, defaultProcessId, stopOnError, maxDurationMs, dryRun, stopOnForegroundChange,
            observer, guard: null, cancellationToken);

    /// <summary>The same run, asking <paramref name="guard"/> what each step may do.</summary>
    public BatchResult Run(
        IReadOnlyList<BatchStep> steps,
        int? defaultProcessId,
        bool stopOnError,
        int? maxDurationMs,
        bool dryRun,
        bool stopOnForegroundChange,
        IStepObserver? observer,
        BatchGuard? guard,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(steps);

        List<StepResult> results = new(steps.Count);
        int? failedAtIndex = null;
        bool timedOut = false;
        bool foregroundChanged = false;
        bool guardForeground = stopOnForegroundChange && !dryRun;
        HashSet<int> batchProcessIds = steps
            .Select(step => step.ProcessId ?? defaultProcessId)
            .OfType<int>()
            .ToHashSet();
        ForegroundSample baseline = guardForeground ? _foreground.Read() : default;
        Bitmap? reference = null;
        Stopwatch stopwatch = Stopwatch.StartNew();
        int? inProgress = null;
        try
        {

            for (int i = 0; i < steps.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (maxDurationMs is int budget && stopwatch.ElapsedMilliseconds >= budget)
                {
                    timedOut = true;
                    break;
                }

                BatchStep step = steps[i];
                // The person's stop ends the batch whatever stopOnError says.
                if (!dryRun && UserActivityPolicy.EvaluateStop() is { } stopped)
                {
                    OperationResult refusal = UserActivityRefusals.ToResult(stopped);
                    results.Add(new StepResult(
                        i, step.Action ?? string.Empty, step.Label, false, refusal.Error, refusal.Data));
                    failedAtIndex ??= i;
                    break;
                }

                bool screenStep = IsScreenAction(Normalize(step.Action));
                if ((step.ProcessId ?? defaultProcessId) is int guarded &&
                    guard?.Authorize(guarded, screenStep) is { } denied)
                {
                    results.Add(new StepResult(
                        i, step.Action ?? string.Empty, step.Label, false, denied.Error, denied.Data));
                    failedAtIndex ??= i;
                    break;
                }

                // A visual-change wait must compare against the screen before the
                // action that precedes it, or a fast change happens before its reference.
                // A window that does not answer gives no such picture: the action is not sent.
                // Taken ahead of the foreground check, because waiting for it can take long.
                OperationResult? unpictured = null;
                if (screenStep && !dryRun && i + 1 < steps.Count &&
                    Normalize(steps[i + 1].Action) == WaitVisualChangeAction)
                {
                    reference?.Dispose();
                    reference = null;
                    int? remainingMs = maxDurationMs is int total
                        ? (int)Math.Max(0, total - stopwatch.ElapsedMilliseconds)
                        : null;
                    try
                    {
                        reference = TryCaptureReference(
                            steps[i + 1], defaultProcessId, new StepContext(remainingMs, cancellationToken));
                    }
                    catch (TargetNotRespondingException ex)
                    {
                        unpictured = ReferenceRefusal(step, ex);
                    }
                    // The picture can take long: the caller may have given up and the budget run out since.
                    cancellationToken.ThrowIfCancellationRequested();
                    if (unpictured is null && maxDurationMs is int end && stopwatch.ElapsedMilliseconds >= end)
                    {
                        timedOut = true;
                        break;
                    }
                }

                if (guardForeground && screenStep)
                {
                    ForegroundSample current = _foreground.Read();
                    if (!ForegroundGuard.Accepts(baseline, current, _foreground.Exists(baseline.Handle), batchProcessIds))
                    {
                        results.Add(new StepResult(
                            i, step.Action ?? string.Empty, step.Label, false,
                            ForegroundGuard.Describe(baseline, current),
                            new { expectedForeground = baseline, actualForeground = current }));
                        failedAtIndex ??= i;
                        foregroundChanged = true;
                        break;
                    }
                }

                StepContext context = new(
                    maxDurationMs is int limit
                        ? (int)Math.Max(1, limit - stopwatch.ElapsedMilliseconds)
                        : null,
                    cancellationToken)
                {
                    Raised = guard?.Raised,
                };
                inProgress = i;
                Notify(observer, listener => listener.Starting(i));
                OperationResult outcome =
                    unpictured ?? ExecuteSafely(step, defaultProcessId, dryRun, reference, context);
                inProgress = null;
                if (context.Cut is { } cut && ReportCut(cut, outcome) is { } reported)
                {
                    outcome = reported;
                    timedOut = true;
                }
                if (Normalize(step.Action) == WaitVisualChangeAction)
                {
                    reference?.Dispose();
                    reference = null;
                }
                StepResult finished = new(
                    i, step.Action ?? string.Empty, step.Label, outcome.Success, outcome.Error, outcome.Data);
                results.Add(finished);
                Notify(observer, listener => listener.Finished(finished));
                if (guardForeground && screenStep)
                {
                    baseline = _foreground.Read();
                }

                if (!outcome.Success)
                {
                    failedAtIndex ??= i;
                    if (stopOnError)
                    {
                        break;
                    }
                }
            }

        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new BatchCanceledException(
                Journal() with { Success = false, Cancelled = true }, inProgress, ex, cancellationToken);
        }
        finally
        {
            reference?.Dispose();
        }

        return Journal();

        BatchResult Journal() => new(
            failedAtIndex is null && !timedOut, results.Count(r => r.Success), steps.Count, failedAtIndex, results,
            Exceptions: null, TimedOut: timedOut, ForegroundChanged: foregroundChanged);
    }

    // A listener only watches: its failure must not cost the batch or the input already sent.
    private static void Notify(IStepObserver? observer, Action<IStepObserver> notification)
    {
        if (observer is null)
        {
            return;
        }
        try
        {
            notification(observer);
        }
        catch (Exception ex) when (!IsFatal(ex))
        {
            Debug.WriteLine($"[winsight] Step observer failed: {ex.Message}");
        }
    }

    private Bitmap? TryCaptureReference(BatchStep wait, int? defaultProcessId, StepContext context)
    {
        if ((wait.ProcessId ?? defaultProcessId) is not int processId)
        {
            return null;
        }
        // The picture has the patience of the wait it serves. Invalid options are refused
        // by the wait itself and earn no patience here.
        VisualWaitOptions options = VisualOptions(wait);
        options = options.Validate() is null ? FitToBudget(options, context) : new VisualWaitOptions(TimeoutMs: 0);
        try
        {
            return VisualWaiter.Grab(
                () => _waits.CaptureReference(processId, wait),
                options,
                new StopwatchClock(context.Token),
                context.Token);
        }
        catch (Exception ex) when (ex is not TargetNotRespondingException &&
            !IsFatal(ex) && !IsAbandoned(ex, context.Token))
        {
            // GDI+ fails with several exception types, none of which may cost the
            // journal. The wait captures its own reference when it runs.
            return null;
        }
    }

    private static OperationResult ReferenceRefusal(BatchStep step, TargetNotRespondingException exception)
    {
        ClassifiedFailure failure = FailureClassifier.Classify(exception);
        return OperationResult.FailureWith(
            $"{step.Action} step not sent: the wait_visual_change that follows needs a picture of the window " +
            $"taken before it. {FailureClassifier.Describe(exception)}",
            new { code = failure.Code, cause = failure.Cause });
    }

    /// <summary>The failure to report for a step the budget shortened, or null when that did not matter.</summary>
    private static OperationResult? ReportCut(BudgetCut cut, OperationResult outcome)
    {
        bool ranOut = outcome.Data is WaitOutcome { ConditionMet: false } or VisualWaitResult { Met: false }
            or HoverResult;
        // A shortened hold, or a shortened hover that saw no tooltip, succeeds
        // without doing what was asked.
        bool fellShort = outcome.Success && (cut.Hold || outcome.Data is HoverResult { Tooltip: null });
        if (!fellShort && (outcome.Success || !ranOut))
        {
            return null;
        }
        string note = string.Create(
            CultureInfo.InvariantCulture,
            $"The batch budget cut this {(cut.Hold ? "hold" : "wait")} to {cut.GrantedMs} ms (requested {cut.RequestedMs} ms).");
        return outcome with { Success = false, Error = outcome.Error is null ? note : $"{outcome.Error} {note}" };
    }

    private OperationResult ExecuteSafely(
        BatchStep step, int? defaultProcessId, bool dryRun, Bitmap? reference, StepContext context)
    {
        try
        {
            return Execute(step, defaultProcessId, dryRun, reference, context);
        }
        catch (Exception ex) when (!IsFatal(ex) && !IsAbandoned(ex, context.Token))
        {
            ClassifiedFailure failure = FailureClassifier.Classify(ex);
            // A stop is the person's decision, not a failing step: its own text stays.
            if (failure.Code == UserActivityPolicy.StoppedByUserCode)
            {
                return OperationResult.FailureWith(
                    FailureClassifier.Describe(ex), new { code = failure.Code, retryable = false });
            }
            return OperationResult.FailureWith(
                $"{step.Action} step threw: {FailureClassifier.Describe(ex)}",
                new { code = failure.Code, cause = failure.Cause });
        }
    }

    private OperationResult Execute(
        BatchStep step, int? defaultProcessId, bool dryRun, Bitmap? reference, StepContext context)
    {
        string action = Normalize(step.Action);
        if (action.Length == 0)
        {
            return OperationResult.Failure("BatchStep is missing 'action'.");
        }

        int? processId = step.ProcessId ?? defaultProcessId;
        if (processId is not int pid)
        {
            return OperationResult.Failure(
                $"'{action}' step has no processId and no batch-level processId default was provided.");
        }

        if (ValidateStep(action, step) is { } validationError)
        {
            return validationError;
        }

        // Resolved here, not when the batch starts: an earlier step may have moved
        // the window. Ahead of the dry run, which validates it too.
        WindowIdentity? captured = null;
        if (step.CaptureId is not null && IsPointAction(action))
        {
            TryCoordinateSpace(step.CoordinateSpace, out bool windowRelative, out _);
            int x = step.X!.Value;
            int y = step.Y!.Value;
            if (CaptureStore.Apply(
                    step.CaptureId, _captures, pid, windowRelative, step.WindowTitle, ref x, ref y, out captured)
                is { } refused)
            {
                return refused;
            }
            step = step with { X = x, Y = y };
        }

        if (dryRun && IsMutatingAction(action))
        {
            return OperationResult.OkWith(new
            {
                dryRun = true,
                action,
                processId = pid,
                locator = Locator(step),
                step.Text,
                step.Chord,
                step.Mode,
                step.ItemName,
                step.X,
                step.Y,
                step.ClickStyle,
                step.CoordinateSpace,
                step.AllowOutOfWindow,
                step.SettleMs,
                step.FocusWindow,
                step.Delta,
                step.Horizontal,
                step.HoldMs,
                step.WindowTitle,
                step.OutputPath,
                step.Region,
                step.Scale,
                step.CaptureId,
            });
        }

        if (IsScreenAction(action) && _sessionLock() is { } sessionLocked)
        {
            return UserActivityRefusals.ToResult(sessionLocked);
        }

        if (IsScreenAction(action) && _yield() is { } userActive)
        {
            return UserActivityRefusals.ToResult(userActive);
        }

        return action switch
        {
            "click" => Click(step, pid, context.Raised),
            "click_point" => ClickPoint(step, pid, captured, context.Raised),
            "scroll_point" => ScrollPoint(step, pid, captured, context.Raised),
            "hover_point" => HoverPoint(step, pid, context, captured),
            "type" => Type(step, pid, context.Raised),
            "type_keys" => TypeKeys(step, pid, context.Raised),
            "key_chord" => KeyChord(step, pid, context.Raised),
            "select" => Select(step, pid),
            "hover" => Hover(step, pid, context),
            "wait" => Wait(step, pid, context),
            WaitVisualChangeAction => _waits.VisualChange(
                pid, step, FitToBudget(VisualOptions(step), context), reference, context.Token),
            WaitVisualStableAction => _waits.VisualStable(
                pid, step, FitToBudget(VisualOptions(step), context), context.Token),
            "assert" when IsTextVisible(step) => AssertTextVisible(step, pid),
            "assert" => Assert(step, pid),
            "get_state" => GetState(step, pid),
            "screenshot" => Screenshot(step, pid),
            _ => OperationResult.Failure(
                $"Unknown action \"{step.Action}\". Accepted: {AcceptedActions}."),
        };
    }

    private static OperationResult? ValidateStep(string action, BatchStep step)
    {
        return action switch
        {
            "click" => ValidateClick(step),
            "click_point" => ValidateClickPoint(step),
            "scroll_point" => ValidatePoint(step, "scroll_point") ?? ValidateDelta(step),
            "hover_point" => ValidatePoint(step, "hover_point") ??
                (PointerDispatch.ValidateHold(step.HoldMs) is { } holdError ? OperationResult.Failure(holdError) : null),
            "type_keys" => ValidateTypeKeys(step),
            "type" => step.Text is null
                ? OperationResult.Failure("type step requires text.")
                : null,
            "key_chord" => ValidateKeyChord(step),
            "select" => string.IsNullOrEmpty(step.ItemName)
                ? OperationResult.Failure("select step requires itemName.")
                : null,
            "wait" => ValidateWait(step),
            WaitVisualChangeAction or WaitVisualStableAction => VisualOptions(step).Validate() is { } invalid
                ? OperationResult.Failure($"{action} step: {invalid}")
                : null,
            "assert" when IsTextVisible(step) => string.IsNullOrWhiteSpace(step.ExpectedValue)
                ? OperationResult.Failure("assert text_visible requires expectedValue, the text to find.")
                : null,
            "assert" => AssertionEvaluator.TryParseOperator(step.Operator, out _)
                ? null
                : OperationResult.Failure(
                    $"assert step has unknown operator \"{step.Operator}\". " +
                    $"Accepted: {AssertionEvaluator.AcceptedOperators}, {VisualTextMatcher.TextVisibleOperator}."),
            "screenshot" => ValidateScreenshot(step),
            "hover" or "get_state" => null,
            _ => OperationResult.Failure(
                $"Unknown action \"{step.Action}\". Accepted: {AcceptedActions}."),
        };
    }

    private static OperationResult? ValidateScreenshot(BatchStep step)
    {
        if (string.IsNullOrEmpty(step.OutputPath))
        {
            return OperationResult.Failure(ScreenshotMissingPath);
        }
        string? invalid = CaptureImage.ValidateScale(step.Scale ?? CaptureImage.FullScale) ??
            WindowRegion.ValidateShape(step.Region);
        return invalid is { } error
            ? OperationResult.Failure($"screenshot step: {error}")
            : null;
    }

    private static OperationResult? ValidateWait(BatchStep step)
    {
        if (!WaitConditionParser.TryParse(step.Condition, out WaitCondition condition))
        {
            return OperationResult.Failure(
                $"wait step has unknown condition \"{step.Condition}\". " +
                $"Accepted values: {WaitConditionParser.AcceptedValues}.");
        }
        return ElementWaiter.Validate(
            Locator(step), condition, step.TimeoutMs, step.PollIntervalMs, step.ExpectedValue,
            step.StableForMs, step.ExpectedCount) is { } error
            ? OperationResult.Failure(error)
            : null;
    }

    private static OperationResult? ValidateClick(BatchStep step)
    {
        return TryClickStyle(step.ClickStyle, out _, out OperationResult error)
            ? null
            : error;
    }

    private static OperationResult? ValidateClickPoint(BatchStep step)
    {
        if (step.X is not int || step.Y is not int)
        {
            return OperationResult.Failure("click_point step requires x and y.");
        }
        if (!TryClickStyle(step.ClickStyle, out _, out OperationResult clickError))
        {
            return clickError;
        }
        if (PointerDispatch.ValidateSettle(step.SettleMs) is { } settleError)
        {
            return OperationResult.Failure(settleError);
        }
        return TryCoordinateSpace(step.CoordinateSpace, out _, out OperationResult spaceError)
            ? null
            : spaceError;
    }

    private static OperationResult? ValidatePoint(BatchStep step, string action)
    {
        if (step.X is not int || step.Y is not int)
        {
            return OperationResult.Failure($"{action} step requires x and y.");
        }
        if (PointerDispatch.ValidateSettle(step.SettleMs) is { } settleError)
        {
            return OperationResult.Failure(settleError);
        }
        return TryCoordinateSpace(step.CoordinateSpace, out _, out OperationResult spaceError) ? null : spaceError;
    }

    private static OperationResult? ValidateDelta(BatchStep step)
    {
        if (step.Delta is not int delta)
        {
            return OperationResult.Failure("scroll_point step requires delta.");
        }
        return PointerDispatch.ValidateScroll(delta) is { } deltaError ? OperationResult.Failure(deltaError) : null;
    }

    private OperationResult ScrollPoint(
        BatchStep step, int processId, WindowIdentity? captured, RaisedWindowCheck? raised)
    {
        TryCoordinateSpace(step.CoordinateSpace, out bool windowRelative, out _);
        return _invoker.ScrollPoint(
            processId, step.X!.Value, step.Y!.Value, step.Delta!.Value, step.Horizontal ?? false, step.WindowTitle,
            windowRelative, step.AllowOutOfWindow ?? false, step.FocusWindow ?? false, step.SettleMs, captured, raised);
    }

    private static VisualWaitOptions FitToBudget(VisualWaitOptions options, StepContext context) =>
        context.Fit(options.TimeoutMs, hold: false) is int granted
            ? options with { TimeoutMs = granted }
            : options;

    private OperationResult HoverPoint(
        BatchStep step, int processId, StepContext context, WindowIdentity? captured)
    {
        if (step.HoldMs is int hold && context.Fit(hold, hold: true) is int granted)
        {
            step = step with { HoldMs = granted };
        }
        TryCoordinateSpace(step.CoordinateSpace, out bool windowRelative, out _);
        return _waits.HoverPoint(processId, step, windowRelative, captured, context.Raised);
    }

    private static OperationResult? ValidateTypeKeys(BatchStep step)
    {
        if (TextTyper.Validate(step.Text) is { } invalid)
        {
            return OperationResult.Failure($"type_keys step: {invalid}");
        }
        return TypeKeysMode.TryParse(step.Mode, out _, out string? modeError)
            ? null
            : OperationResult.Failure(modeError!);
    }

    private OperationResult TypeKeys(BatchStep step, int processId, RaisedWindowCheck? raised)
    {
        if (!TypeKeysMode.TryParse(step.Mode, out bool paste, out string? modeError))
        {
            return OperationResult.Failure(modeError!);
        }
        if (paste && ClipboardPolicy.Refusal("type_keys step mode=paste") is { } refusal)
        {
            return OperationResult.Failure(refusal);
        }
        return _invoker.TypeKeys(
            processId, step.Text!, step.WindowTitle, paste, restoreDelayMs: step.RestoreDelayMs, raisedCheck: raised);
    }

    private static OperationResult? ValidateKeyChord(BatchStep step)
    {
        return KeyboardChordParser.TryParse(step.Chord, out _, out string? parseError)
            ? null
            : OperationResult.Failure(parseError!);
    }

    private OperationResult Click(BatchStep step, int processId, RaisedWindowCheck? raised)
    {
        if (!TryClickStyle(step.ClickStyle, out ClickStyle style, out OperationResult? error))
        {
            return error;
        }
        return _invoker.Click(processId, Locator(step), style, step.WindowTitle, raised);
    }

    private OperationResult ClickPoint(
        BatchStep step, int processId, WindowIdentity? captured, RaisedWindowCheck? raised)
    {
        if (step.X is not int x || step.Y is not int y)
        {
            return OperationResult.Failure("click_point step requires x and y.");
        }
        if (!TryClickStyle(step.ClickStyle, out ClickStyle style, out OperationResult? error))
        {
            return error;
        }
        if (!TryCoordinateSpace(step.CoordinateSpace, out bool windowRelative, out OperationResult? spaceError))
        {
            return spaceError;
        }
        return _invoker.ClickPoint(
            processId,
            x,
            y,
            style,
            step.WindowTitle,
            windowRelative,
            step.AllowOutOfWindow ?? false,
            expectedWindow: captured,
            focusWindow: step.FocusWindow ?? false,
            settleMs: step.SettleMs,
            raisedCheck: raised);
    }

    private OperationResult Type(BatchStep step, int processId, RaisedWindowCheck? raised)
    {
        if (step.Text is null)
        {
            return OperationResult.Failure("type step requires text.");
        }
        return _invoker.Type(
            processId, Locator(step), step.Text, step.WindowTitle, step.FocusWindow ?? false, raisedCheck: raised);
    }

    private OperationResult KeyChord(BatchStep step, int processId, RaisedWindowCheck? raised)
    {
        if (string.IsNullOrEmpty(step.Chord))
        {
            return OperationResult.Failure("key_chord step requires chord.");
        }
        return _invoker.SendKeyChord(processId, step.Chord, step.WindowTitle, raisedCheck: raised);
    }

    private OperationResult Select(BatchStep step, int processId)
    {
        if (string.IsNullOrEmpty(step.ItemName))
        {
            return OperationResult.Failure("select step requires itemName.");
        }
        return _invoker.SelectItem(processId, Locator(step), step.ItemName, step.WindowTitle);
    }

    private OperationResult Hover(BatchStep step, int processId, StepContext context)
    {
        int requestedMs = step.TimeoutMs ?? ActionInvoker.DefaultTooltipTimeoutMs;
        // An invalid timeout is left to the invoker, which refuses it.
        int? granted = requestedMs is > 0 and <= ActionInvoker.MaxTooltipTimeoutMs
            ? context.Fit(requestedMs, hold: false)
            : null;
        return _waits.Hover(processId, step, Locator(step), granted, context.Token);
    }

    private OperationResult Wait(BatchStep step, int processId, StepContext context)
    {
        if (!WaitConditionParser.TryParse(step.Condition, out WaitCondition condition))
        {
            return OperationResult.Failure(
                $"wait step has unknown condition \"{step.Condition}\". " +
                $"Accepted values: {WaitConditionParser.AcceptedValues}.");
        }
        int? granted = context.Fit(step.TimeoutMs ?? UiaDefaults.ResolveWaitTimeoutMs(), hold: false);
        return _waits.Element(processId, step, Locator(step), condition, granted, context.Token);
    }

    private static bool IsTextVisible(BatchStep step) =>
        string.Equals(step.Operator?.Trim(), VisualTextMatcher.TextVisibleOperator, StringComparison.OrdinalIgnoreCase);

    private static VisualWaitOptions VisualOptions(BatchStep step) =>
        new(
            step.TimeoutMs ?? VisualWaitOptions.DefaultTimeoutMs,
            step.PollIntervalMs ?? VisualWaitOptions.DefaultPollMs,
            step.StableComparisons ?? VisualWaitOptions.DefaultStableComparisons,
            step.Threshold,
            step.LocalThreshold);

    private OperationResult AssertTextVisible(BatchStep step, int processId)
    {
        OperationResult read = _text.Read(processId, step.WindowTitle, step.Region);
        if (!read.Success)
        {
            return read;
        }
        VisualTextResult text = (VisualTextResult)read.Data!;
        VisualTextLine? line = VisualTextMatcher.Find(text, step.ExpectedValue!);
        return line is not null
            ? OperationResult.OkWith(new { found = step.ExpectedValue, line })
            : OperationResult.FailureWith(
                $"Assertion failed: \"{step.ExpectedValue}\" is not visible; OCR read: \"{text.Text}\".",
                new { text.Text, text.Region });
    }

    private OperationResult Assert(BatchStep step, int processId)
    {
        if (!AssertionEvaluator.TryParseOperator(step.Operator, out AssertionOperator op))
        {
            return OperationResult.Failure(
                $"assert step has unknown operator \"{step.Operator}\". " +
                $"Accepted: {AssertionEvaluator.AcceptedOperators}.");
        }

        OperationResult read = _stateReader.Read(processId, Locator(step), step.WindowTitle);
        if (!read.Success)
        {
            // The element could not be located; the assertion cannot hold.
            return read;
        }

        ElementState state = (ElementState)read.Data!;
        AssertionResult outcome = AssertionEvaluator.Evaluate(op, step.ExpectedValue, state);
        return outcome.Passed
            ? OperationResult.OkWith(new { assertion = outcome.Detail })
            : OperationResult.Failure($"Assertion failed: {outcome.Detail}");
    }

    private OperationResult GetState(BatchStep step, int processId)
    {
        return _stateReader.Read(processId, Locator(step), step.WindowTitle);
    }

    private OperationResult Screenshot(BatchStep step, int processId)
    {
        if (string.IsNullOrEmpty(step.OutputPath))
        {
            return OperationResult.Failure(ScreenshotMissingPath);
        }
        ScreenshotResult result = _capture.Capture(
            processId, step.OutputPath, step.WindowTitle,
            region: step.Region, scale: step.Scale ?? CaptureImage.FullScale,
            beforeWrite: () => RefuseReplacementWhenStopped(step.OutputPath));
        return OperationResult.OkWith(CaptureStore.Remember(result, _captures));
    }

    // Asked right before the write: the person may have stopped Winsight during the capture.
    private static void RefuseReplacementWhenStopped(string path)
    {
        if (File.Exists(path) && UserActivityPolicy.EvaluateStop() is { } stopped)
        {
            throw new InvalidOperationException(stopped.Message);
        }
    }

    private static ElementLocator Locator(BatchStep step) => new(
        step.AutomationId,
        step.Name,
        step.ClassName,
        step.ControlType,
        step.NameContains,
        step.Index,
        step.DescendantText);

    private static bool TryClickStyle(string? raw, out ClickStyle style, out OperationResult error)
    {
        error = null!;
        if (string.IsNullOrEmpty(raw))
        {
            style = ClickStyle.Primary;
            return true;
        }
        if (ClickStyleParser.TryParse(raw, out style))
        {
            return true;
        }
        error = OperationResult.Failure(
            $"Unknown clickStyle \"{raw}\". Accepted values: {ClickStyleParser.AcceptedValues}.");
        return false;
    }

    private static bool TryCoordinateSpace(string? raw, out bool windowRelative, out OperationResult error)
    {
        error = null!;
        string space = (raw ?? "window").Trim();
        if (string.Equals(space, "window", StringComparison.OrdinalIgnoreCase))
        {
            windowRelative = true;
            return true;
        }
        if (string.Equals(space, "screen", StringComparison.OrdinalIgnoreCase))
        {
            windowRelative = false;
            return true;
        }
        windowRelative = true;
        error = OperationResult.Failure(
            $"Unknown coordinateSpace \"{raw}\". Accepted values: window, screen.");
        return false;
    }

    private static bool IsPointAction(string action) => action is "click_point" or "scroll_point" or "hover_point";

    private static bool IsMutatingAction(string action) =>
        IsScreenAction(action) || action is "screenshot";

    // Steps that send input to the desktop; a screenshot only writes a file.
    /// <summary>True when a step with this action would change the screen.</summary>
    public static bool IsScreenStep(string? action) => IsScreenAction(Normalize(action));

    private static bool IsScreenAction(string action) =>
        action is "click" or "click_point" or "scroll_point" or "hover_point" or "type" or "type_keys" or
            "key_chord" or "select" or "hover";

    private const string WaitVisualChangeAction = "wait_visual_change";
    private const string WaitVisualStableAction = "wait_visual_stable";
    private const string AcceptedActions =
        "click, click_point, scroll_point, hover_point, type, type_keys, key_chord, select, hover, wait, " +
        "wait_visual_change, " +
        "wait_visual_stable, assert, get_state, screenshot";

    private static string Normalize(string? action) => (action ?? string.Empty).Trim().ToLowerInvariant();

    private static bool IsFatal(Exception ex) =>
        ex is OutOfMemoryException or StackOverflowException or ThreadAbortException;

    private static bool IsAbandoned(Exception ex, CancellationToken cancellationToken) =>
        ex is OperationCanceledException && cancellationToken.IsCancellationRequested;

    /// <summary>What a waiting step was cut to by the batch budget.</summary>
    private sealed record BudgetCut(int GrantedMs, int RequestedMs, bool Hold);

    private sealed class StepContext(int? remainingMs, CancellationToken token)
    {
        public CancellationToken Token { get; } = token;

        public RaisedWindowCheck? Raised { get; init; }

        public BudgetCut? Cut { get; private set; }

        /// <summary>The shorter duration to use, or null when the request fits the budget.</summary>
        public int? Fit(int requestedMs, bool hold)
        {
            if (remainingMs is not int remaining || requestedMs <= remaining)
            {
                return null;
            }
            Cut = new BudgetCut(remaining, requestedMs, hold);
            return remaining;
        }
    }

    private sealed class LiveStepWaits(
        ActionInvoker invoker,
        ElementWaiter waiter,
        WindowCapture capture,
        VisualWaiter visual) : IStepWaits
    {
        public OperationResult Hover(
            int processId,
            BatchStep step,
            ElementLocator locator,
            int? maxWaitMs,
            CancellationToken cancellationToken) =>
            invoker.Hover(
                processId, locator, step.ExpectedTooltipText, step.WindowTitle, maxWaitMs ?? step.TimeoutMs,
                cancellationToken);

        public OperationResult Element(
            int processId,
            BatchStep step,
            ElementLocator locator,
            WaitCondition condition,
            int? maxWaitMs,
            CancellationToken cancellationToken) =>
            waiter.Wait(
                processId,
                locator,
                condition,
                step.TimeoutMs,
                step.PollIntervalMs,
                step.WindowTitle,
                step.ExpectedValue,
                step.StableForMs,
                step.ExpectedCount,
                step.ChildControlType,
                maxWaitMs: maxWaitMs,
                cancellationToken: cancellationToken);

        public OperationResult VisualChange(
            int processId,
            BatchStep step,
            VisualWaitOptions options,
            Bitmap? reference,
            CancellationToken cancellationToken) =>
            visual.WaitForChange(processId, step.WindowTitle, step.Region, options, reference, cancellationToken);

        public OperationResult VisualStable(
            int processId,
            BatchStep step,
            VisualWaitOptions options,
            CancellationToken cancellationToken) =>
            visual.WaitForStable(processId, step.WindowTitle, step.Region, options, cancellationToken);

        public Bitmap CaptureReference(int processId, BatchStep wait) =>
            capture.CaptureFrame(processId, wait.WindowTitle, wait.Region).Detach();

        public OperationResult HoverPoint(
            int processId, BatchStep step, bool windowRelative, WindowIdentity? expectedWindow) =>
            HoverPoint(processId, step, windowRelative, expectedWindow, raised: null);

        public OperationResult HoverPoint(
            int processId, BatchStep step, bool windowRelative, WindowIdentity? expectedWindow,
            RaisedWindowCheck? raised) =>
            invoker.HoverPoint(
                processId, step.X!.Value, step.Y!.Value, step.HoldMs, step.WindowTitle,
                windowRelative, step.AllowOutOfWindow ?? false, step.FocusWindow ?? false, step.SettleMs,
                expectedWindow, raised);
    }
}
