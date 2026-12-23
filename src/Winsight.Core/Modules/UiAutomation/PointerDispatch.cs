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

using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using FlaUI.Core.Input;
using Winsight.Core.Models;
using Winsight.Core.Modules.UserActivity;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>Diagnostics returned by a single synthetic pointer move.</summary>
internal readonly record struct PointerMoveResult(
    uint SendInputCount,
    int LastWin32Error,
    int NormalizedX,
    int NormalizedY,
    VirtualDesktopBounds VirtualDesktop,
    string Method = PointerMoveMethods.SendInputVirtualDesk);

/// <summary>The physical pointer operations a click is made of; replaced by a recorder in tests.</summary>
internal interface IPointerDriver
{
    Point Position { get; }

    PointerMoveResult MoveTo(Point point);

    /// <summary>
    /// Single SetCursorPos diagnostic probe used only on failure paths to
    /// classify foreground rejection. Returns null when the driver does not
    /// implement a separate probe.
    /// </summary>
    PointerMoveResult? ProbeSetCursorPos(Point point) => null;

    void Wait(int milliseconds);

    /// <summary>Press and release at the current position, without moving.</summary>
    void Click(MouseButton button);

    /// <summary>Two press and release pairs at the current position, without moving.</summary>
    void DoubleClick(MouseButton button);

    /// <summary>Turn the wheel by whole notches at the current position; positive is up, or right when horizontal.</summary>
    void Scroll(int notches, bool horizontal);

    /// <summary>Hold a button down at the current position; <see cref="Up"/> must follow.</summary>
    void Down(MouseButton button);

    /// <summary>Release a button held by <see cref="Down"/>.</summary>
    void Up(MouseButton button);

    /// <summary>Time to wait before a press at the current position so that it cannot merge with the previous click.</summary>
    int DoubleClickGuardMs(MouseButton button) => 0;
}

/// <summary>Pauses of one drag: before the press, after it, after each move, and before the release.</summary>
internal readonly record struct DragTiming(int SettleMs, int HoldMs, int StepDelayMs, int DropDelayMs);

internal sealed class NativePointerDriver : IPointerDriver
{
    private const int SystemMetricDoubleClickWidth = 36;
    private const int SystemMetricDoubleClickHeight = 37;

    public static readonly NativePointerDriver Instance = new();

    private readonly ClickPacer _pacer = new(
        () => Environment.TickCount64,
        () => (int)NativeMethods.GetDoubleClickTime(),
        () => new Size(
            NativeMethods.GetSystemMetrics(SystemMetricDoubleClickWidth),
            NativeMethods.GetSystemMetrics(SystemMetricDoubleClickHeight)));

    public Point Position =>
        PointerDiagnostics.ReadCursorPos() is { } pt ? new Point(pt.X, pt.Y) : Mouse.Position;

    public PointerMoveResult MoveTo(Point point) =>
        PointerDiagnostics.MoveSendInputVirtualDesk(point);

    public PointerMoveResult? ProbeSetCursorPos(Point point) =>
        PointerDiagnostics.MoveSetCursorPos(point);

    public void Wait(int milliseconds) => Thread.Sleep(milliseconds);

    public void Down(MouseButton button) => SyntheticInput.Send(() => Mouse.Down(button));

    public void Up(MouseButton button) => SyntheticInput.Send(() => Mouse.Up(button));

    public int DoubleClickGuardMs(MouseButton button) => _pacer.DelayFor(button, Position);

    // Press and release are sent here rather than through Mouse.Click: that call
    // sleeps inside itself to avoid a double click, which would stretch the input
    // bracket over whatever a person does meanwhile.
    public void Click(MouseButton button)
    {
        SeparateFromPreviousClick(button);
        PressAndRelease(button);
        _pacer.Record(button, Position);
    }

    public void DoubleClick(MouseButton button)
    {
        SeparateFromPreviousClick(button);
        PressAndRelease(button);
        PressAndRelease(button);
        _pacer.Record(button, Position);
    }

    private void SeparateFromPreviousClick(MouseButton button)
    {
        if (DoubleClickGuardMs(button) is > 0 and int delay)
        {
            Wait(delay);
        }
    }

    private void PressAndRelease(MouseButton button)
    {
        Down(button);
        Up(button);
    }

    public void Scroll(int notches, bool horizontal)
    {
        if (horizontal)
        {
            SyntheticInput.Send(() => Mouse.HorizontalScroll(notches));
        }
        else
        {
            SyntheticInput.Send(() => Mouse.Scroll(notches));
        }
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern uint GetDoubleClickTime();

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);
    }
}

/// <summary>
/// Clicks in three beats: move the pointer, let the target see the move, then
/// press at the current position. Immediate-mode UIs (iced on winit) resolve
/// hover from the last WM_MOUSEMOVE once per frame and act on that hover when
/// the button goes down; a move and a press sent together act on the previous
/// pointer position. The press is refused when the pointer did not reach the
/// target: <c>input_context_blocked</c> when a job UI restriction or
/// non-interactive window station blocks input,
/// <c>foreground_rejects_synthetic_input</c> when a SetCursorPos probe returns
/// FALSE with error 0 or the foreground is a configured rejecting host,
/// <c>move_not_applied</c> when it never left its starting position, or
/// <c>cursor_moved</c> when something else moved it to another position.
/// </summary>
public static class PointerDispatch
{
    /// <summary>Default wait between the move and the press, long enough for a few frames.</summary>
    public const int DefaultSettleMs = 150;

    /// <summary>Upper bound for a caller-supplied settle.</summary>
    public const int MaxSettleMs = 2000;

    /// <summary>Rounding slack between the pointer position set and the one read back.</summary>
    internal const int CursorTolerancePx = 1;

    internal const string CursorMovedCode = "cursor_moved";

    internal const string MoveNotAppliedCode = "move_not_applied";

    /// <summary>Largest wheel turn one call sends, in notches.</summary>
    public const int MaxScrollNotches = 50;

    /// <summary>Longest time a hover keeps the pointer still after the settle.</summary>
    public const int MaxHoverHoldMs = 10_000;

    /// <summary>Validate a caller-supplied settle; null means the default.</summary>
    public static string? ValidateSettle(int? settleMs) =>
        settleMs is < 0 or > MaxSettleMs
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"settleMs must be between 0 and {MaxSettleMs} (got {settleMs}).")
            : null;

    /// <summary>Validate a wheel turn: a non-zero number of notches within the bound.</summary>
    public static string? ValidateScroll(int notches) =>
        notches is 0 or < -MaxScrollNotches or > MaxScrollNotches
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"delta must be a non-zero number of wheel notches between -{MaxScrollNotches} and {MaxScrollNotches} (got {notches}).")
            : null;

    /// <summary>Validate a hover hold; null means no hold beyond the settle.</summary>
    public static string? ValidateHold(int? holdMs) =>
        holdMs is < 0 or > MaxHoverHoldMs
            ? string.Create(
                CultureInfo.InvariantCulture, $"holdMs must be between 0 and {MaxHoverHoldMs} (got {holdMs}).")
            : null;

    /// <summary>
    /// Move to <paramref name="point"/>, settle, check the pointer is still
    /// there, then turn the wheel. Windows sends the wheel to the window under
    /// the pointer, so the pointer must be on the target first.
    /// </summary>
    internal static OperationResult? Scroll(
        Point point,
        int notches,
        bool horizontal,
        int? settleMs = null,
        Func<string?>? revalidate = null,
        IPointerDriver? driver = null,
        IntegrityComparison? integrity = null)
    {
        IPointerDriver pointer = driver ?? NativePointerDriver.Instance;
        if (Settle(pointer, point, settleMs, revalidate, integrity) is { } refusal)
        {
            return refusal;
        }
        pointer.Scroll(notches, horizontal);
        return null;
    }

    /// <summary>
    /// Move to <paramref name="point"/>, settle, and keep the pointer there for
    /// <paramref name="holdMs"/> so hover effects and tooltips can appear. The
    /// pointer is checked again after the hold.
    /// </summary>
    internal static OperationResult? Hover(
        Point point,
        int? holdMs = null,
        int? settleMs = null,
        Func<string?>? revalidate = null,
        IPointerDriver? driver = null,
        IntegrityComparison? integrity = null)
    {
        IPointerDriver pointer = driver ?? NativePointerDriver.Instance;
        if (Settle(pointer, point, settleMs, revalidate, integrity) is { } refusal)
        {
            return refusal;
        }
        if (holdMs is > 0)
        {
            pointer.Wait(holdMs.Value);
            return CheckPosition(pointer, point, holdMs.Value, startPosition: null, moveResult: null, integrity: integrity);
        }
        return null;
    }

    /// <summary>
    /// Move to <paramref name="point"/>, wait <paramref name="settleMs"/>, check
    /// the pointer is still there, run <paramref name="revalidate"/> (a hover
    /// may have opened a popup over the point), then press. Returns null on
    /// success, or the failure that stopped the press.
    /// </summary>
    internal static OperationResult? Click(
        Point point,
        ClickStyle style,
        int? settleMs = null,
        Func<string?>? revalidate = null,
        IPointerDriver? driver = null,
        IntegrityComparison? integrity = null)
    {
        IPointerDriver pointer = driver ?? NativePointerDriver.Instance;
        // Waited before the checks, so that they describe the desktop the press lands on.
        MouseButton button = style == ClickStyle.RightClick ? MouseButton.Right : MouseButton.Left;
        if (Settle(pointer, point, settleMs, revalidate, integrity, () => pointer.DoubleClickGuardMs(button)) is { } refusal)
        {
            return refusal;
        }

        switch (style)
        {
            case ClickStyle.DoubleClick:
                pointer.DoubleClick(MouseButton.Left);
                break;
            case ClickStyle.RightClick:
                pointer.Click(MouseButton.Right);
                break;
            default:
                pointer.Click(MouseButton.Left);
                break;
        }
        return null;
    }

    /// <summary>
    /// Run <paramref name="check"/> before anything moves, then hand
    /// <paramref name="dispatch"/> the same check to repeat after its settle.
    /// The dispatch hook carries text only, so the structured refusal is kept here.
    /// </summary>
    internal static OperationResult? Guarded(
        Func<OperationResult?> check,
        Func<Func<string?>, OperationResult?> dispatch)
    {
        if (check() is { } before)
        {
            return before;
        }
        OperationResult? after = null;
        OperationResult? result = dispatch(() => (after = check())?.Error);
        return after ?? result;
    }

    /// <summary>
    /// Move to <paramref name="from"/>, settle, check the pointer arrived and
    /// run <paramref name="revalidate"/>, then hold the left button, visit
    /// <paramref name="moves"/> and release. The button is released even when a
    /// move fails. The stop switch is read before each move and before the release,
    /// and <paramref name="releaseCheck"/> judges where the pointer then is: a
    /// refusal of either goes back to <paramref name="from"/> and releases there.
    /// Returns null on success, or what stopped the press or the drop.
    /// </summary>
    internal static OperationResult? Drag(
        Point from,
        IReadOnlyList<Point> moves,
        DragTiming timing,
        Func<string?>? revalidate = null,
        IPointerDriver? driver = null,
        IntegrityComparison? integrity = null,
        Func<Point, OperationResult?>? releaseCheck = null)
    {
        IPointerDriver pointer = driver ?? NativePointerDriver.Instance;
        if (Settle(pointer, from, timing.SettleMs, revalidate, integrity) is { } refusal)
        {
            return refusal;
        }
        pointer.Down(MouseButton.Left);
        bool drop = false;
        try
        {
            pointer.Wait(timing.HoldMs);
            foreach (Point move in moves)
            {
                if (DragStopped() is { } stopped)
                {
                    return stopped;
                }
                pointer.MoveTo(move);
                pointer.Wait(timing.StepDelayMs);
            }
            pointer.Wait(timing.DropDelayMs);
            if ((DragStopped() ?? releaseCheck?.Invoke(pointer.Position)) is { } cancelled)
            {
                return cancelled;
            }
            drop = true;
        }
        finally
        {
            Release(pointer, drop ? null : from, timing.StepDelayMs);
        }
        return null;
    }

    private static OperationResult? DragStopped() =>
        StopSignal.Current.Read() is { Stopped: true } stop
            ? UserActivityRefusals.ToResult(
                UserActivityPolicy.StopRefusal(stop.SinceUtc, "The drag was cancelled before the drop."))
            : null;

    // A drag that is not dropped goes back first: releasing where it started moves nothing.
    private static void Release(IPointerDriver pointer, Point? back, int waitMs)
    {
        try
        {
            if (back is { } origin)
            {
                pointer.MoveTo(origin);
                pointer.Wait(waitMs);
            }
        }
        finally
        {
            pointer.Up(MouseButton.Left);
        }
    }

    private readonly record struct MoveAttemptTrace(
        string Method,
        uint ApiResult,
        int LastWin32Error,
        int AfterX,
        int AfterY);

    private static OperationResult? Settle(
        IPointerDriver pointer,
        Point point,
        int? settleMs,
        Func<string?>? revalidate,
        IntegrityComparison? integrity,
        Func<int>? beforeChecks = null)
    {
        int settle = settleMs ?? DefaultSettleMs;
        Point startPosition = pointer.Position;
        PointerMoveResult moveResult = pointer.MoveTo(point);
        pointer.Wait(settle);
        if (beforeChecks?.Invoke() is > 0 and int extraWait)
        {
            pointer.Wait(extraWait);
        }
        if (CheckPosition(pointer, point, settle, startPosition, moveResult, integrity) is { } moved)
        {
            return moved;
        }
        if (revalidate?.Invoke() is { } refusal)
        {
            return OperationResult.Failure(refusal);
        }
        // Revalidating reads other processes and takes time: the pointer is read
        // again, last, so that nothing slow separates this from the press.
        return CheckPosition(pointer, point, settle, startPosition: null, moveResult: null, integrity: integrity);
    }

    private static OperationResult? CheckPosition(
        IPointerDriver pointer,
        Point target,
        int waitedMs,
        Point? startPosition,
        PointerMoveResult? moveResult,
        IntegrityComparison? integrity)
    {
        Point actual = pointer.Position;
        if (IsNear(actual, target))
        {
            return null;
        }

        if (startPosition is Point start && IsNear(actual, start))
        {
            InputContextSnapshot inputContext = InputContext.Capture();
            if (InputContext.EvaluateBlock(inputContext) is { } blocked)
            {
                Console.Error.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[winsight] {InputContext.InputContextBlockedCode} restrictions=[{string.Join(",", blocked.Restrictions)}] winSta={inputContext.WindowStation ?? "?"} desktop={inputContext.ThreadDesktop ?? "?"}/{inputContext.InputDesktop ?? "?"}"));
                return OperationResult.FailureWith(
                    blocked.Message,
                    new
                    {
                        code = blocked.Code,
                        restrictions = blocked.Restrictions,
                        inputContext = blocked.Context,
                    });
            }

            List<MoveAttemptTrace> attemptTraces = new();
            if (moveResult is PointerMoveResult primary)
            {
                attemptTraces.Add(new MoveAttemptTrace(
                    primary.Method,
                    primary.SendInputCount,
                    primary.LastWin32Error,
                    actual.X,
                    actual.Y));
            }

            PointerMoveResult? setCursorPosProbe = pointer.ProbeSetCursorPos(target);
            if (setCursorPosProbe is PointerMoveResult probe)
            {
                Point afterProbe = pointer.Position;
                attemptTraces.Add(new MoveAttemptTrace(
                    PointerMoveMethods.SetCursorPos,
                    probe.SendInputCount,
                    probe.LastWin32Error,
                    afterProbe.X,
                    afterProbe.Y));
            }

            ForegroundProcessInfo? foreground = ForegroundInputPolicy.ReadForeground();
            PointerClipRect? clipCursor = PointerDiagnostics.ReadClipCursor();
            CursorStateInfo? cursorInfo = PointerDiagnostics.ReadCursorInfo();

            bool setCursorPosRejected = setCursorPosProbe is { SendInputCount: 0, LastWin32Error: 0 };
            bool knownRejectingHost = ForegroundInputPolicy.IsKnownRejectingHost(foreground?.ProcessName);
            bool foregroundRejected = setCursorPosRejected || knownRejectingHost;

            string integrityDetail = integrity is not null
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"currentIntegrity={ProcessIntegrity.FormatIntegrity(integrity.Current)}, targetIntegrity={ProcessIntegrity.FormatIntegrity(integrity.Target)}, uipiBlocked={integrity.IsUipiBlocked}")
                : "integrity=unknown";
            string sendInputDetail = moveResult is PointerMoveResult move
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"method={move.Method}, SendInput={move.SendInputCount}, win32Error={move.LastWin32Error}, normalized=({move.NormalizedX}, {move.NormalizedY}), virtualDesktop=({move.VirtualDesktop.Left},{move.VirtualDesktop.Top} {move.VirtualDesktop.Width}x{move.VirtualDesktop.Height})")
                : "SendInput=unknown";
            string attemptsDetail = attemptTraces.Count > 0
                ? $"attempts=[{string.Join("; ", attemptTraces.Select(t => $"{t.Method}:res={t.ApiResult},err={t.LastWin32Error},pos=({t.AfterX},{t.AfterY})"))}]"
                : "attempts=[]";
            string fgDetail = string.Create(
                CultureInfo.InvariantCulture,
                $"fg={foreground?.ProcessName ?? "?"}({foreground?.ProcessId ?? 0})");
            string contextDetail = InputContext.FormatSummary(inputContext);

            string errorCode = foregroundRejected
                ? ForegroundInputPolicy.ForegroundRejectsSyntheticInputCode
                : MoveNotAppliedCode;
            string? hint = foregroundRejected ? ForegroundInputPolicy.HintFor(foreground) : null;

            string probeDetail = setCursorPosProbe is PointerMoveResult measuredProbe
                ? string.Create(CultureInfo.InvariantCulture, $"set_cursor_pos res={measuredProbe.SendInputCount}, err={measuredProbe.LastWin32Error}; ")
                : string.Empty;

            if (foregroundRejected)
            {
                Console.Error.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[winsight] {ForegroundInputPolicy.ForegroundRejectsSyntheticInputCode} fg={foreground?.ProcessName ?? "unknown"}({foreground?.ProcessId ?? 0}) target=({target.X},{target.Y}) {probeDetail}knownHost={knownRejectingHost}"));
            }

            string message = foregroundRejected
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"{errorCode}: foreground process {foreground?.ProcessName ?? "unknown"} (PID {foreground?.ProcessId ?? 0}) rejected synthetic pointer input from ({actual.X}, {actual.Y}) to ({target.X}, {target.Y}) ({probeDetail}{attemptsDetail}; {fgDetail}; {integrityDetail}; {contextDetail}). {hint}")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{MoveNotAppliedCode}: the pointer remained at its starting position ({actual.X}, {actual.Y}) instead of moving to ({target.X}, {target.Y}) after {waitedMs} ms ({sendInputDetail}; {attemptsDetail}; {fgDetail}; {integrityDetail}; {contextDetail}). The synthetic move was not applied or was dropped by the OS.");

            object data = new
            {
                code = errorCode,
                hint,
                startX = start.X,
                startY = start.Y,
                expectedX = target.X,
                expectedY = target.Y,
                actualX = actual.X,
                actualY = actual.Y,
                moveMethod = moveResult?.Method,
                attemptTraces,
                foregroundWindow = foreground,
                clipCursor,
                cursorInfo,
                sendInputCount = moveResult?.SendInputCount,
                lastWin32Error = moveResult?.LastWin32Error,
                normalizedX = moveResult?.NormalizedX,
                normalizedY = moveResult?.NormalizedY,
                virtualDesktop = moveResult is PointerMoveResult m
                    ? new
                    {
                        left = m.VirtualDesktop.Left,
                        top = m.VirtualDesktop.Top,
                        width = m.VirtualDesktop.Width,
                        height = m.VirtualDesktop.Height,
                    }
                    : null,
                dpiAwareness = ProcessDpiAwareness.DescribeCurrent(),
                integrity = integrity is not null
                    ? new
                    {
                        current = integrity.Current.Name,
                        currentRid = integrity.Current.Rid,
                        target = integrity.Target.Name,
                        targetRid = integrity.Target.Rid,
                        uipiBlocked = integrity.IsUipiBlocked,
                    }
                    : null,
                inputContext,
            };
            return OperationResult.FailureWith(message, data);
        }

        string movedMessage = string.Create(
            CultureInfo.InvariantCulture,
            $"{CursorMovedCode}: the pointer is at ({actual.X}, {actual.Y}) instead of ({target.X}, {target.Y}) after {waitedMs} ms; other input moved it. Check get_user_activity before retrying.");

        return OperationResult.FailureWith(
            movedMessage,
            new
            {
                code = CursorMovedCode,
                startX = startPosition?.X,
                startY = startPosition?.Y,
                expectedX = target.X,
                expectedY = target.Y,
                actualX = actual.X,
                actualY = actual.Y,
            });
    }

    private static bool IsNear(Point a, Point b) =>
        Math.Abs((long)a.X - b.X) <= CursorTolerancePx && Math.Abs((long)a.Y - b.Y) <= CursorTolerancePx;
}
