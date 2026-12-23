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
using System.Globalization;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Winsight.Core.Models;
using Winsight.Core.Modules.Clipboard;
using FlaUIControlType = FlaUI.Core.Definitions.ControlType;

namespace Winsight.Core.Modules.UiAutomation;

public sealed partial class ActionInvoker
{
    private const string PointOcclusionAdvice =
        "Pass focusWindow=true to raise the target window, or close the covering one, then retry.";
    private const string DragOcclusionAdvice = "Close or move the covering window, then retry.";

    /// <summary>
    /// Click at a coordinate without locating an element through UI Automation.
    /// This is the escape hatch for surfaces UIA cannot see (custom Canvas,
    /// SkiaSharp, DirectX), and the action partner of <c>find_element_visually</c>.
    /// When <paramref name="windowRelative"/> is true the point is interpreted in
    /// the target window's coordinate space (same origin as a full-window
    /// screenshot) and translated to screen space; otherwise it is treated as an
    /// absolute screen coordinate. The pointer moves first, settles for
    /// <paramref name="settleMs"/> (see <see cref="PointerDispatch"/>), and the
    /// press happens only if it is still there. With
    /// <paramref name="focusWindow"/> the target window is raised and verified
    /// in the foreground before the point is validated.
    /// </summary>
    public OperationResult ClickPoint(
        int processId,
        int x,
        int y,
        ClickStyle style = ClickStyle.Primary,
        string? windowTitle = null,
        bool windowRelative = true,
        bool allowOutOfWindow = false,
        WindowIdentity? expectedWindow = null,
        bool focusWindow = false,
        int? settleMs = null,
        RaisedWindowCheck? raisedCheck = null)
    {
        if (PointerDispatch.ValidateSettle(settleMs) is { } settleError)
        {
            return OperationResult.Failure(settleError);
        }
        if (CheckInputIntegrity(processId, out IntegrityComparison integrity) is { } blocked)
        {
            return blocked;
        }
        using DesktopInputLease desktopLease = DesktopInputLease.Acquire();
        lock (DesktopInputGate)
        {
            return PointActionCore(
                processId, x, y, windowTitle, windowRelative, allowOutOfWindow, expectedWindow, focusWindow, raisedCheck,
                (point, revalidate) => PointerDispatch.Click(point, style, settleMs, revalidate, integrity: integrity));
        }
    }

    /// <summary>
    /// Turn the mouse wheel by <paramref name="notches"/> at a coordinate, with
    /// the same coordinate spaces, window checks, <paramref name="focusWindow"/>
    /// and pointer settle as <see cref="ClickPoint"/>. Positive notches scroll
    /// up, or right when <paramref name="horizontal"/>.
    /// </summary>
    public OperationResult ScrollPoint(
        int processId,
        int x,
        int y,
        int notches,
        bool horizontal = false,
        string? windowTitle = null,
        bool windowRelative = true,
        bool allowOutOfWindow = false,
        bool focusWindow = false,
        int? settleMs = null,
        WindowIdentity? expectedWindow = null,
        RaisedWindowCheck? raisedCheck = null)
    {
        if ((PointerDispatch.ValidateScroll(notches) ?? PointerDispatch.ValidateSettle(settleMs)) is { } invalid)
        {
            return OperationResult.Failure(invalid);
        }
        if (CheckInputIntegrity(processId, out IntegrityComparison integrity) is { } blocked)
        {
            return blocked;
        }
        using DesktopInputLease desktopLease = DesktopInputLease.Acquire();
        lock (DesktopInputGate)
        {
            return PointActionCore(
                processId, x, y, windowTitle, windowRelative, allowOutOfWindow, expectedWindow, focusWindow, raisedCheck,
                (point, revalidate) => PointerDispatch.Scroll(point, notches, horizontal, settleMs, revalidate, integrity: integrity));
        }
    }

    /// <summary>
    /// Rest the pointer on a coordinate, with the same checks as
    /// <see cref="ClickPoint"/>, and keep it there for <paramref name="holdMs"/>
    /// so hover styles and tooltips of a drawn UI appear. Nothing is pressed.
    /// </summary>
    public OperationResult HoverPoint(
        int processId,
        int x,
        int y,
        int? holdMs = null,
        string? windowTitle = null,
        bool windowRelative = true,
        bool allowOutOfWindow = false,
        bool focusWindow = false,
        int? settleMs = null,
        WindowIdentity? expectedWindow = null,
        RaisedWindowCheck? raisedCheck = null)
    {
        if ((PointerDispatch.ValidateHold(holdMs) ?? PointerDispatch.ValidateSettle(settleMs)) is { } invalid)
        {
            return OperationResult.Failure(invalid);
        }
        if (CheckInputIntegrity(processId, out IntegrityComparison integrity) is { } blocked)
        {
            return blocked;
        }
        using DesktopInputLease desktopLease = DesktopInputLease.Acquire();
        lock (DesktopInputGate)
        {
            return PointActionCore(
                processId, x, y, windowTitle, windowRelative, allowOutOfWindow, expectedWindow, focusWindow, raisedCheck,
                (point, revalidate) => PointerDispatch.Hover(point, holdMs, settleMs, revalidate, integrity: integrity));
        }
    }

    /// <summary>
    /// Read-only-safe diagnostic probe for a point inside an authorized target
    /// window: tries all four Windows pointer movement methods in order,
    /// measures GetCursorPos and GetPhysicalCursorPos immediately and after
    /// 50 ms / 150 ms, restores the original cursor position after each
    /// attempt, and reports ClipCursor, GetCursorInfo, mouse button states,
    /// mouse acceleration, foreground process, and input context.
    /// </summary>
    public OperationResult DiagnosePointer(
        int processId,
        int x,
        int y,
        string? windowTitle = null,
        bool windowRelative = true)
    {
        using DesktopInputLease desktopLease = DesktopInputLease.Acquire();
        lock (DesktopInputGate)
        {
            if (!TryResolveClickWindow(
                    processId, x, y, windowTitle, windowRelative, allowOutOfWindow: false, expectedWindow: null,
                    out WindowIdentity window, out string? resolveError))
            {
                return OperationResult.Failure(resolveError!);
            }

            int screenX;
            int screenY;
            if (windowRelative)
            {
                WindowBounds bounds = window.Bounds;
                if (!WindowPointMapper.Contains(bounds.Width, bounds.Height, x, y))
                {
                    return WindowGeometry.OutOfBounds(
                        $"Window-relative point ({x}, {y}) is outside the target window bounds " +
                        $"{bounds.Width}x{bounds.Height}. Pass coordinates within the window, or use " +
                        "screen-space coordinates.",
                        bounds);
                }
                (screenX, screenY) = WindowPointMapper.ToScreen(bounds.Left, bounds.Top, x, y);
            }
            else
            {
                screenX = x;
                screenY = y;
                if (!WindowGeometry.TryResolveBoundsContainingPoint(
                        processId,
                        windowTitle,
                        screenX,
                        screenY,
                        out _,
                        out string? boundsError))
                {
                    return OperationResult.Failure(boundsError!);
                }
            }

            PointerDiagnosticReport report = PointerDiagnostics.RunDiagnostic(new System.Drawing.Point(screenX, screenY));
            return OperationResult.OkWith(report);
        }
    }

    private OperationResult PointActionCore(
        int processId, int x, int y, string? windowTitle,
        bool windowRelative, bool allowOutOfWindow, WindowIdentity? expectedWindow,
        bool focusWindow, RaisedWindowCheck? raisedCheck,
        Func<System.Drawing.Point, Func<string?>, OperationResult?> dispatch)
    {
        if (expectedWindow is not null && expectedWindow.ProcessId != processId)
        {
            return OperationResult.Failure("The captured window belongs to a different process.");
        }
        if (!TryResolveClickWindow(processId, x, y, windowTitle, windowRelative, allowOutOfWindow, expectedWindow,
                out WindowIdentity window, out string? resolveError))
        {
            return OperationResult.Failure(resolveError!);
        }
        if (focusWindow)
        {
            WindowFocusResult focus = FocusHandle(
                new IntPtr(window.Handle), windowTitle ?? string.Empty, processId);
            if (!focus.Success)
            {
                return focus.ToOperationResult();
            }
            if (raisedCheck?.Invoke(processId, window.Handle) is { } refused)
            {
                return refused;
            }
            // Raising a minimized or covered window can move it: resolve its frame again.
            if (expectedWindow is null)
            {
                if (!TryResolveClickWindow(processId, x, y, windowTitle, windowRelative, allowOutOfWindow, null,
                        out WindowIdentity raised, out resolveError))
                {
                    return OperationResult.Failure(resolveError!);
                }
                if (raised.Handle != window.Handle)
                {
                    return OperationResult.Failure(FocusedWindowChanged);
                }
                window = raised;
            }
        }
        int screenX;
        int screenY;
        if (windowRelative)
        {
            WindowBounds bounds = window.Bounds;
            if (!WindowPointMapper.Contains(bounds.Width, bounds.Height, x, y))
            {
                return WindowGeometry.OutOfBounds(
                    $"Window-relative point ({x}, {y}) is outside the target window bounds " +
                    $"{bounds.Width}x{bounds.Height}. Pass coordinates within the window, or use " +
                    "screen-space coordinates.",
                    bounds);
            }
            (screenX, screenY) = WindowPointMapper.ToScreen(bounds.Left, bounds.Top, x, y);
        }
        else
        {
            screenX = x;
            screenY = y;
            if (!allowOutOfWindow)
            {
                if (!WindowGeometry.TryResolveBoundsContainingPoint(
                        processId,
                        windowTitle,
                        screenX,
                        screenY,
                        out _,
                        out string? error))
                {
                    return OperationResult.Failure(error!);
                }
            }
        }

        System.Drawing.Point point = new(screenX, screenY);
        bool allowOtherWindow = allowOutOfWindow && expectedWindow is null;
        // Check before the move, then again after the settle: hovering can open
        // a popup over the point.
        return PointerDispatch.Guarded(
            () => WindowGeometry.CheckPointRecipient(
                window, screenX, screenY, allowOtherWindow, PointOcclusionAdvice),
            revalidate => dispatch(point, revalidate))
            ?? OperationResult.OkWith(new ClickPointResult(screenX, screenY));
    }

    private static bool TryResolveClickWindow(
        int processId, int x, int y, string? windowTitle, bool windowRelative, bool allowOutOfWindow,
        WindowIdentity? expectedWindow, out WindowIdentity window, out string? error)
    {
        if (expectedWindow is not null)
        {
            window = expectedWindow;
            error = null;
            return true;
        }
        return WindowGeometry.TryResolveWindow(
            processId, windowTitle, out window, out error,
            screenPoint: !windowRelative && !allowOutOfWindow ? new System.Drawing.Point(x, y) : null);
    }

    /// <summary>The element's clickable point, or the center of its bounds when it publishes none.</summary>
    private static System.Drawing.Point ClickablePoint(AutomationElement element)
    {
        if (element.TryGetClickablePoint(out System.Drawing.Point clickable))
        {
            return clickable;
        }
        System.Drawing.Rectangle bounds = element.BoundingRectangle;
        return new System.Drawing.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
    }

    /// <summary>
    /// Press the left button on <paramref name="source"/>, hold it, move in
    /// paced steps to <paramref name="target"/> and release, so OLE drag and
    /// drop (WPF <c>DragDrop.DoDragDrop</c>) starts, tracks and drops. Each
    /// endpoint is an element (center plus offset) or a point; points are
    /// window-relative when <paramref name="windowRelative"/> is true. The
    /// source window is brought to the foreground first. Each point must reach
    /// its element, or the window its coordinates refer to (a screen point: a
    /// window of the target process); <paramref name="allowOutOfWindow"/>
    /// releases the check of the target point.
    /// </summary>
    public OperationResult Drag(
        int processId,
        DragEndpoint source,
        DragEndpoint target,
        DragOptions? options = null,
        string? windowTitle = null,
        bool windowRelative = true,
        bool allowOutOfWindow = false,
        Func<int, string?>? recipientRefusal = null,
        RaisedWindowCheck? raisedCheck = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        DragOptions pacing = options ?? new DragOptions();
        string? invalid = source.Validate("source") ?? target.Validate("target") ?? pacing.Validate();
        if (invalid is not null)
        {
            return OperationResult.Failure(invalid);
        }

        if (CheckInputIntegrity(processId, out IntegrityComparison integrity) is { } blocked)
        {
            return blocked;
        }

        using DesktopInputLease desktopLease = DesktopInputLease.Acquire();
        lock (DesktopInputGate)
        {
            using UIA3Automation automation = UiaClient.Create();
            // A drag is physical input: raise the target window first, so a
            // window left on top of it does not swallow the press.
            if (FocusDragSource(automation, processId, source, windowTitle, raisedCheck) is { } focusFailure)
            {
                return focusFailure;
            }

            if (!TryResolveDragPoint(automation, processId, source, "source", windowTitle, windowRelative,
                    out System.Drawing.Point from, out Func<OperationResult?>? sourceCheck, out OperationResult? failure) ||
                !TryResolveDragPoint(automation, processId, target, "target", windowTitle, windowRelative,
                    out System.Drawing.Point to, out Func<OperationResult?>? targetCheck, out failure))
            {
                return failure!;
            }
            // A drop outside the target may land on any process: ask who owns the window there.
            OperationResult? DragRefusal() => sourceCheck!() ??
                (allowOutOfWindow ? DropRefusal(to, RootWindowOwner, recipientRefusal) : targetCheck!());

            int threshold = Math.Max(
                GetSystemMetrics(SystemMetricDragWidth),
                GetSystemMetrics(SystemMetricDragHeight));
            IReadOnlyList<System.Drawing.Point> moves = DragPath.Plan(from, to, pacing.Steps, threshold);

            DragTiming timing = new(pacing.StepDelayMs, pacing.HoldMs, pacing.StepDelayMs, pacing.DropDelayMs);
            return PointerDispatch.Guarded(
                DragRefusal,
                revalidate => PointerDispatch.Drag(
                    from, moves, timing, revalidate, integrity: integrity,
                    releaseCheck: actual => ReleaseRefusal(
                        actual, processId, allowOutOfWindow, RootWindowOwner, recipientRefusal)))
                ?? OperationResult.OkWith(new DragResult(from.X, from.Y, to.X, to.Y, moves.Count));
        }
    }

    /// <summary>
    /// Why the drop point may not receive the release, or null. The owner is 0
    /// when no window or no process can be read there.
    /// </summary>
    internal static OperationResult? DropRefusal(
        System.Drawing.Point point,
        Func<System.Drawing.Point, int> ownerAt,
        Func<int, string?>? recipientRefusal) =>
        recipientRefusal?.Invoke(ownerAt(point)) is { } refusal ? OperationResult.Failure(refusal) : null;

    /// <summary>
    /// Why the button may not be released where the pointer actually is, or null.
    /// Only the owner of the window there is read: a drag may move or resize the
    /// target, and shows windows of its own.
    /// </summary>
    internal static OperationResult? ReleaseRefusal(
        System.Drawing.Point actual,
        int targetProcessId,
        bool allowOutOfWindow,
        Func<System.Drawing.Point, int> ownerAt,
        Func<int, string?>? recipientRefusal)
    {
        int owner = ownerAt(actual);
        if (owner == targetProcessId)
        {
            return null;
        }
        if (allowOutOfWindow)
        {
            return DropRefusal(actual, _ => owner, recipientRefusal);
        }
        return OperationResult.FailureWith(
            $"{WindowGeometry.PointOccludedCode}: {DragContext("release", actual)}another application's window " +
            $"is under the pointer, so the drag was cancelled before the drop. {DragOcclusionAdvice}",
            new { code = WindowGeometry.PointOccludedCode });
    }

    internal static int RootWindowOwner(System.Drawing.Point point)
    {
        IntPtr window = WindowFromPoint(point);
        if (window == IntPtr.Zero)
        {
            return 0;
        }
        _ = GetWindowThreadProcessId(GetAncestor(window, AncestorRoot), out uint processId);
        return (int)processId;
    }

    private static bool TryResolveDragPoint(
        UIA3Automation automation,
        int processId,
        DragEndpoint endpoint,
        string role,
        string? windowTitle,
        bool windowRelative,
        out System.Drawing.Point point,
        out Func<OperationResult?>? check,
        out OperationResult? failure)
    {
        point = default;
        check = null;
        failure = null;
        if (!endpoint.IsPoint)
        {
            ElementSearchResult search = ElementFinder.FindSingle(automation, processId, endpoint.Locator!, windowTitle);
            if (!search.Found)
            {
                failure = OperationResult.FailureWith($"Drag {role}: {search.Error}", search.Candidates);
                return false;
            }
            AutomationElement element = search.Element!;
            ScrollIntoViewIfOffscreen(element);
            System.Drawing.Rectangle rect = element.BoundingRectangle;
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                failure = OperationResult.Failure(
                    $"Drag {role} element has invalid bounds {rect.Width}x{rect.Height}.");
                return false;
            }
            System.Drawing.Point aimed = new(
                rect.Left + rect.Width / 2 + endpoint.OffsetX,
                rect.Top + rect.Height / 2 + endpoint.OffsetY);
            point = aimed;
            long hostRoot = ElementPointer.HostRoot(automation, element);
            long matched = search.Match!.WindowHandle.ToInt64();
            check = () => ElementPointer.Refusal(
                rect.Width, rect.Height, aimed, hostRoot, matched,
                () => ElementPointer.PointReaches(automation, element, aimed),
                DragContext(role, aimed));
            return true;
        }

        if (!windowRelative)
        {
            System.Drawing.Point screen = new(endpoint.X!.Value, endpoint.Y!.Value);
            point = screen;
            check = () => CheckDragScreenPoint(processId, screen, role);
            return true;
        }
        if (!WindowGeometry.TryResolveWindow(processId, windowTitle, out WindowIdentity window, out string? error))
        {
            failure = OperationResult.Failure($"Drag {role}: {error}");
            return false;
        }
        WindowBounds bounds = window.Bounds;
        if (!WindowPointMapper.Contains(bounds.Width, bounds.Height, endpoint.X!.Value, endpoint.Y!.Value))
        {
            failure = WindowGeometry.OutOfBounds(
                $"Drag {role} point ({endpoint.X}, {endpoint.Y}) is outside the target window bounds " +
                $"{bounds.Width}x{bounds.Height}.",
                bounds);
            return false;
        }
        (int screenX, int screenY) = WindowPointMapper.ToScreen(
            bounds.Left, bounds.Top, endpoint.X.Value, endpoint.Y.Value);
        System.Drawing.Point mapped = new(screenX, screenY);
        point = mapped;
        // The window the coordinates refer to, not whichever of the process covers the point.
        check = () => WindowGeometry.CheckPointRecipient(
            window, mapped.X, mapped.Y, allowOtherWindow: false, DragOcclusionAdvice, DragContext(role, mapped));
        return true;
    }

    // An element source names its window; raising the process's topmost window
    // instead could raise a dialog that covers it.
    private OperationResult? FocusDragSource(
        UIA3Automation automation, int processId, DragEndpoint source, string? windowTitle,
        RaisedWindowCheck? raisedCheck)
    {
        WindowFocusResult focus;
        if (source.IsPoint)
        {
            focus = FocusProcess(processId, windowTitle);
        }
        else
        {
            ElementSearchResult search = ElementFinder.FindSingle(automation, processId, source.Locator!, windowTitle);
            if (!search.Found)
            {
                return OperationResult.FailureWith($"Drag source: {search.Error}", search.Candidates);
            }
            IntPtr host = new(ElementPointer.HostRoot(automation, search.Element!));
            // A menu or tooltip cannot take the foreground: raise the window behind it.
            focus = host == IntPtr.Zero || NativeWindowEnumerator.IsTransient(host)
                ? FocusProcess(processId, windowTitle)
                : FocusHandle(host, search.Match!.Candidate.WindowTitle, processId);
        }
        return focus.Success
            ? raisedCheck?.Invoke(processId, focus.WindowHandle.ToInt64())
            : focus.ToOperationResult();
    }

    private const uint AncestorRoot = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(System.Drawing.Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    private static string DragContext(string role, System.Drawing.Point point) =>
        string.Create(CultureInfo.InvariantCulture, $"Drag {role} ({point.X}, {point.Y}): ");

    private static OperationResult? CheckDragScreenPoint(int processId, System.Drawing.Point point, string role)
    {
        string context = DragContext(role, point);
        return WindowGeometry.TryResolveWindow(processId, null, out WindowIdentity window, out string? error, point)
            ? WindowGeometry.CheckPointRecipient(
                window, point.X, point.Y, allowOtherWindow: false, DragOcclusionAdvice, context)
            : OperationResult.Failure(context + error);
    }
}
