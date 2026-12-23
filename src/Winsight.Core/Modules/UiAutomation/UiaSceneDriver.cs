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
using System.Security.Cryptography;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Patterns;
using FlaUI.UIA3;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>Captures and revalidates live UIA identities, not index-based guesses.</summary>
public sealed class UiaSceneDriver : ISceneDriver
{
    /// <summary>Error code of an action refused because its target is disabled and otherwise unchanged.</summary>
    public const string TargetDisabledCode = "target_disabled";

    internal const int MaximumText = 512;
    private const string TargetDisabledMessage = "stale: target is disabled.";
    private const string StaleTargetMessage = "stale: target identity, state, or geometry changed.";
    private const string StaleAdditionalTargetMessage = "stale: an additional target changed.";
    private const string DisabledAdditionalTargetMessage = "stale: an additional target is disabled.";
    private const int DragSteps = 12;
    // Let the target process the pointer around the press and the release, and each step of the path.
    private const int DragSettleMs = 100;
    private const int DragStepDelayMs = 120;

    /// <summary>Actions made of UIA pattern calls only, allowed with <see cref="SceneAction.BackgroundOnly"/>.</summary>
    internal static readonly IReadOnlySet<string> BackgroundActions = new HashSet<string>(StringComparer.Ordinal)
    {
        "activate", "set_value", "select", "select_many", "select_item", "expand", "collapse", "scroll", "scroll_into_view",
    };

    // Raw reads: a failure must reach WalkHealth, or the node would pass for one that does not match.
    private static readonly NodeReads<AutomationElement> LiveReads = new(
        ControlType: static element => element.Properties.ControlType.ValueOrDefault,
        WindowHandle: static element => element.Properties.NativeWindowHandle.ValueOrDefault.ToInt64(),
        AutomationId: static element => element.Properties.AutomationId.ValueOrDefault ?? string.Empty,
        Name: static element => element.Properties.Name.ValueOrDefault ?? string.Empty,
        ClassName: static element => element.Properties.ClassName.ValueOrDefault ?? string.Empty,
        Value: static element => SafeUiaProperties.GetIsPassword(element)
            ? null
            : element.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault,
        Children: static element => element.FindAllChildren());

    private readonly WindowDiscovery _discovery;

    public UiaSceneDriver(WindowDiscovery? discovery = null, RaisedWindowCheck? raisedCheck = null)
    {
        _discovery = discovery ?? new WindowDiscovery();
        RaisedCheck = raisedCheck;
    }

    /// <summary>Asked by <see cref="Act"/> before the input or the pattern; none when null.</summary>
    internal RaisedWindowCheck? RaisedCheck { get; }

    public SceneCapture Capture(
        int processId,
        string? title,
        int maximum,
        TimeSpan? timeBudget = null,
        TimeProvider? timeProvider = null)
    {
        using UIA3Automation automation = UiaClient.Create();
        IReadOnlyList<WindowDescriptor> windows = _discovery.List(processId);
        List<SceneElement> nodes = new();
        TraversalBudget budget = CreateBudget(timeBudget, timeProvider);
        WalkHealth health = new();
        Walk<AutomationElement, string>(
            ResolveRoots(automation, processId, title, windows, health),
            static element => element.FindAllChildren(),
            (element, window, parentIdentity) =>
            {
                if (IsSeparateWindow(element, SafeUiaProperties.GetControlType(element), window)) return (false, null);
                SceneElement node = Read(element, window, Reference(nodes.Count), parentIdentity);
                nodes.Add(node);
                return (true, !string.IsNullOrEmpty(node.Identity)
                    ? node.Identity
                    : FallbackIdentity(node.Window.Handle, node.Role, node.Locator.AutomationId ?? node.Name));
            },
            () => nodes.Count >= maximum,
            budget,
            health);
        return Captured(windows, nodes, budget, health) with
        {
            SurfaceHint = health.NotResponding is null ? null : TargetNotRespondingException.SceneHint,
        };
    }

    /// <summary>What a finished walk captured.</summary>
    internal static SceneCapture Captured(
        IReadOnlyList<WindowDescriptor> windows,
        IReadOnlyList<SceneElement> elements,
        TraversalBudget budget,
        WalkHealth health)
    {
        // A silent window is the reason to give, even when waiting for it also used up the time. It also
        // stops the walk: what it holds cannot be compared with another walk that only lost branches.
        bool silent = health.NotResponding is not null;
        return new SceneCapture(
            windows, elements, budget.IsTruncated, "uia",
            TruncationReason: silent ? TraversalTruncationReasons.ComError : budget.TruncationReason)
        {
            Gaps = budget.Gaps | (silent ? SceneGaps.Stopped : SceneGaps.None),
        };
    }

    /// <summary>
    /// The same walk as <see cref="Capture"/>, reading per node only what the
    /// locator needs; only the matches are read in full.
    /// </summary>
    public SceneCapture CaptureMatching(int processId, string? title, ElementLocator target, TimeSpan? timeBudget = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        using UIA3Automation automation = UiaClient.Create();
        IReadOnlyList<WindowDescriptor> windows = _discovery.List(processId);
        List<SceneElement> matches = new();
        TraversalBudget budget = CreateBudget(timeBudget, timeProvider: null);
        WalkHealth health = new();
        Search(
            ResolveRoots(automation, processId, title, windows, health),
            LiveReads,
            target,
            WindowGeometry.RootOf,
            (element, window, parent) =>
            {
                string? parentIdentity = parent is null ? null : IdentityOf(parent, window);
                matches.Add(Read(element, window, Reference(matches.Count), parentIdentity));
            },
            budget,
            health);
        return Captured(windows, matches, budget, health);
    }

    public ElementState? ReadPinned(int processId, SceneElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (string.IsNullOrEmpty(element.Identity) || element.Window.ProcessId != processId) return null;
        (IntPtr handle, string title) = NativeWindowEnumerator.VisibleTopLevelWindows(processId)
            .FirstOrDefault(w => w.Handle.ToInt64() == element.Window.Handle);
        if (handle == IntPtr.Zero) return null;
        using UIA3Automation automation = UiaClient.Create();
        try
        {
            using WindowReadGuard guard = new(handle, processId);
            return ReadState(
                guard.Read(() => automation.FromHandle(handle)), element.Identity, title, handle, guard);
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            // The window or the element closed while it was read. A window that does not
            // answer leaves by TargetNotRespondingException: its element has not left.
            return null;
        }
    }

    /// <summary>
    /// The state of the element of <paramref name="identity"/> under <paramref name="root"/>,
    /// or null when it is not there. <paramref name="guard"/> is the one of the window of the root.
    /// </summary>
    internal static ElementState? ReadState(
        AutomationElement root, string identity, string title, IntPtr handle, WindowReadGuard guard)
    {
        AutomationElement? found = FindByIdentity(root, identity);
        if (found is null) return null;
        ElementCandidate candidate = new(
            0, SafeUiaProperties.GetAutomationId(found), SafeUiaProperties.GetName(found),
            SafeUiaProperties.GetControlType(found).ToString(), SafeUiaProperties.GetClassName(found),
            title, 0, string.Empty);
        return ReadLive(
            () => ElementStateReader.BuildState(new ElementMatch(found, candidate, handle)),
            () => guard.Read(() => found.Properties.IsOffscreen.ValueOrDefault),
            () => guard.Read(() => found.Properties.HasKeyboardFocus.ValueOrDefault));
    }

    /// <summary>
    /// The state with visibility and focus read raw: a state built from fallbacks
    /// would call an element that no longer answers visible and unfocused.
    /// Null when one of the two reads fails.
    /// </summary>
    internal static ElementState? ReadLive(Func<ElementState> build, Func<bool> isOffscreen, Func<bool> hasFocus)
    {
        try
        {
            return build() with { IsVisible = !isOffscreen(), HasKeyboardFocus = hasFocus() };
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// <see cref="Walk"/> looking for <paramref name="target"/>: <paramref name="found"/>
    /// receives each match with its window and parent.
    /// </summary>
    internal static void Search<TNode>(
        IReadOnlyList<(TNode Element, WindowIdentity Window)> roots,
        NodeReads<TNode> reads,
        ElementLocator target,
        Func<long, long> rootOf,
        Action<TNode, WindowIdentity, TNode?> found,
        TraversalBudget budget,
        WalkHealth health,
        WindowProbes? probes = null)
        where TNode : class
    {
        LocatorSearch<TNode> search = new(reads, target, rootOf, budget, health);
        Walk<TNode, TNode>(
            roots,
            reads.Children,
            (element, window, parent) =>
            {
                (bool enter, bool match) = search.Visit(element, window.Handle);
                if (match) found(element, window, parent);
                return (enter, element);
            },
            static () => false,
            budget,
            health,
            probes);
    }

    /// <summary>
    /// Breadth-first walk of the windows within the budget. A branch that could
    /// not be read leaves the walk truncated, so it cannot prove an absence.
    /// <paramref name="visit"/> says whether to descend and what the children receive.
    /// </summary>
    internal static void Walk<TNode, TContext>(
        IReadOnlyList<(TNode Element, WindowIdentity Window)> roots,
        Func<TNode, TNode[]> readChildren,
        Func<TNode, WindowIdentity, TContext?, (bool Descend, TContext? Context)> visit,
        Func<bool> isFull,
        TraversalBudget budget,
        WalkHealth health,
        WindowProbes? probes = null)
        where TContext : class
    {
        probes ??= WindowProbes.Native;
        foreach ((TNode root, WindowIdentity window) in roots)
        {
            if (budget.IsTimeExceeded()) break;
            IntPtr handle = new(window.Handle);
            if (health.IsOnSilentThread(handle, probes)) continue;
            try
            {
                using WindowReadGuard guard = new(handle, window.ProcessId, health, probes);
                Queue<(TNode Element, TContext? Parent)> queue = new();
                queue.Enqueue((root, null));
                while (queue.Count > 0)
                {
                    if (!budget.TryStep()) break;
                    if (isFull())
                    {
                        budget.MarkTruncated(TraversalTruncationReasons.MaxResults);
                        break;
                    }
                    (TNode element, TContext? parent) = queue.Dequeue();
                    try
                    {
                        (bool descend, TContext? context) = visit(element, window, parent);
                        if (!descend) continue;
                        foreach (TNode child in ReadChildren(element, readChildren, health)) queue.Enqueue((child, context));
                    }
                    catch (COMException) { budget.MarkTruncated(TraversalTruncationReasons.ComError); }
                    catch (FlaUI.Core.Exceptions.PropertyNotSupportedException) { }
                }
            }
            catch (TargetNotRespondingException ex)
            {
                health.DropSilent(ex, handle, probes);
                budget.MarkTruncated(TraversalTruncationReasons.ComError);
            }
            if (budget.TruncationReason is TraversalTruncationReasons.TimeBudget or TraversalTruncationReasons.NodeLimit) break;
            if (budget.IsTruncated && isFull()) break;
        }
        if (health.Failure is not null) budget.MarkTruncated(TraversalTruncationReasons.ComError);
        if (health.Truncated) budget.MarkTruncated(TraversalTruncationReasons.NodeLimit);
    }

    private static TNode[] ReadChildren<TNode>(TNode element, Func<TNode, TNode[]> read, WalkHealth health) =>
        health.TryReadTolerant(() => read(element), out TNode[] children) ? children : [];

    private static TraversalBudget CreateBudget(TimeSpan? timeBudget, TimeProvider? timeProvider) =>
        timeBudget is TimeSpan explicitBudget
            ? new TraversalBudget(explicitBudget, UiaDefaults.MaxTraversalNodes, timeProvider)
            : TraversalBudget.FromEnvironment(UiaDefaults.MaxTraversalNodes, timeProvider);

    private static List<(AutomationElement Element, WindowIdentity Window)> ResolveRoots(
        UIA3Automation automation, int processId, string? title,
        IReadOnlyList<WindowDescriptor> windows, WalkHealth health)
    {
        List<(AutomationElement, WindowIdentity)> roots = new();
        foreach (WindowRoot root in ElementFinder.ResolveWindows(automation, processId, title, health))
        {
            WindowDescriptor? descriptor = windows.FirstOrDefault(w => w.WindowHandle == root.Handle.ToInt64());
            if (descriptor is null) continue;
            roots.Add((root.Element, new WindowIdentity(processId, descriptor.WindowHandle,
                new WindowBounds(descriptor.X, descriptor.Y, descriptor.Width, descriptor.Height))));
        }
        return roots;
    }

    // An owned dialog listed under its owner is walked from its own window instead.
    private static bool IsSeparateWindow(AutomationElement element, ControlType controlType, WindowIdentity window) =>
        controlType == ControlType.Window && NestedWindowRule.IsSeparateRoot(
            SafeUiaProperties.GetNativeWindowHandle(element).ToInt64(), window.Handle, WindowGeometry.RootOf);

    private static string Reference(int index) => "e" + (index + 1).ToString(CultureInfo.InvariantCulture);

    private static string FallbackIdentity(long window, string role, string key) => $"{window}:{role}:{key}";

    private static string IdentityOf(AutomationElement element, WindowIdentity window)
    {
        string identity = string.Join(".", SafeUiaProperties.GetRuntimeId(element));
        if (identity.Length > 0) return identity;
        string automationId = SafeUiaProperties.GetAutomationId(element);
        return FallbackIdentity(
            window.Handle,
            SafeUiaProperties.GetControlType(element).ToString(),
            automationId.Length > 0 ? automationId : Clip(SafeUiaProperties.GetName(element), out _) ?? string.Empty);
    }

    public static SceneElement Read(AutomationElement element, WindowIdentity window, string reference, string? parentIdentity = null)
    {
        string role = SafeUiaProperties.GetControlType(element).ToString();
        string name = SafeUiaProperties.GetName(element);
        bool password = SafeUiaProperties.GetIsPassword(element);
        string? value = password ? null : SafeUiaProperties.GetValue(element);
        Rectangle bounds = SafeUiaProperties.GetBoundingRectangle(element);
        bool isEnabled = SafeUiaProperties.GetIsEnabled(element, fallback: false);
        bool isOffscreen = SafeUiaProperties.GetIsOffscreen(element, fallback: false);
        bool hasKeyboardFocus = SafeUiaProperties.GetHasKeyboardFocus(element);
        bool isKeyboardFocusable = SafeUiaProperties.GetIsKeyboardFocusable(element);
        bool? isSelected = SafeUiaProperties.GetIsSelected(element);
        string? toggleState = SafeUiaProperties.GetToggleState(element);
        string? expandCollapseState = SafeUiaProperties.GetExpandCollapseState(element);
        int[] runtimeId = SafeUiaProperties.GetRuntimeId(element);
        string automationId = SafeUiaProperties.GetAutomationId(element);

        List<string> actions = new();
        if (SafeUiaProperties.Read(() => element.Patterns.Invoke.IsSupported) ||
            SafeUiaProperties.Read(() => element.Patterns.Toggle.IsSupported) ||
            role is "Button" or "MenuItem" or "Hyperlink") actions.Add("activate");
        if (SafeUiaProperties.Read(() => element.Patterns.Value.IsSupported) && !password &&
            !SafeUiaProperties.GetIsValueReadOnly(element)) actions.Add("set_value");
        if (SafeUiaProperties.Read(() => element.Patterns.SelectionItem.IsSupported)) { actions.Add("select"); actions.Add("select_many"); }
        if (SafeUiaProperties.Read(() => element.Patterns.Selection.IsSupported)) actions.Add("select_item");
        if (SafeUiaProperties.Read(() => element.Patterns.Scroll.IsSupported)) actions.Add("scroll");
        if (SafeUiaProperties.Read(() => element.Patterns.ScrollItem.IsSupported)) actions.Add(SceneActionability.ActionScrollIntoView);
        if (SafeUiaProperties.Read(() => element.Patterns.ExpandCollapse.IsSupported)) { actions.Add("expand"); actions.Add("collapse"); }
        if (isKeyboardFocusable) { actions.Add("focus"); actions.Add("key_chord"); }
        if (bounds.Width > 0 && bounds.Height > 0 && !password) { actions.Add(SceneActionability.ActionDragTo); actions.Add(SceneActionability.ActionRightClick); actions.Add(SceneActionability.ActionDoubleClick); }
        ElementLocator locator = new(AutomationId: string.IsNullOrEmpty(automationId) ? null : automationId,
            Name: string.IsNullOrEmpty(automationId) ? name : null, ControlType: role);
        string clippedName = Clip(name, out int? nameLength) ?? string.Empty;
        string? clippedValue = Clip(value, out int? valueLength);
        return new SceneElement(reference, "uia", role, clippedName, clippedValue, isEnabled,
            !isOffscreen, hasKeyboardFocus, isSelected,
            new WindowBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height), actions, window, locator,
            string.Join(".", runtimeId),
            ToggleState: toggleState,
            StateHash: Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name + "\0" + value))),
            ExpandCollapseState: expandCollapseState,
            ParentIdentity: parentIdentity,
            NameLength: nameLength,
            ValueLength: valueLength);
    }

    /// <summary>
    /// Validation and dispatch share the desktop lease. The callback precedes any mutation
    /// but the focus that raises a minimized window for <see cref="RaisedCheck"/>.
    /// A background-only action runs while a person uses the desktop, so every path
    /// that needs the pointer, the keyboard or the focus is refused before the callback.
    /// </summary>
    public OperationResult Act(SceneElement node, SceneAction action, IReadOnlyList<SceneElement> additional, Action beforeDispatch)
    {
        if (action.BackgroundOnly && !BackgroundActions.Contains(action.Action))
        {
            return BackgroundRefusal($"backgroundOnly: '{action.Action}' requires foreground focus or pointer input.");
        }
        using DesktopInputLease lease = action.BackgroundOnly
            ? DesktopInputLease.AcquireWithoutInput()
            : DesktopInputLease.Acquire();
        using UIA3Automation automation = UiaClient.Create();
        (TargetState state, AutomationElement? element) = Resolve(automation, node);
        if (element is null) return Refusal(state, StaleTargetMessage);
        List<AutomationElement> extras = new();
        foreach (SceneElement other in additional)
        {
            (TargetState otherState, AutomationElement? resolved) = Resolve(automation, other);
            if (resolved is null) return AdditionalRefusal(otherState);
            extras.Add(resolved);
        }
        if (!node.Actions.Contains(action.Action, StringComparer.Ordinal)) return OperationResult.Failure("unsupported: action is not exposed by this target.");
        if (!node.Visible && action.Action != "scroll_into_view") return OperationResult.Failure("Target is offscreen; scroll_into_view then observe again.");
        if (action.Action == "drag_to" && additional.Count != 1) return OperationResult.Failure("drag_to requires one destination reference.");
        if (action.Action == "select_many" && extras.Any(e => !e.Patterns.SelectionItem.IsSupported)) return OperationResult.Failure("SelectionItem is required on every target.");
        // Read once: a pattern that vanished after the check would fall back to a click.
        IInvokePattern? invoke = action.Action == "activate" ? element.Patterns.Invoke.PatternOrDefault : null;
        ITogglePattern? toggle = action.Action == "activate" && invoke is null ? element.Patterns.Toggle.PatternOrDefault : null;
        if (action.BackgroundOnly && action.Action == "activate" && invoke is null && toggle is null)
        {
            return BackgroundRefusal("backgroundOnly: target does not support UIA Invoke or Toggle pattern (would require pointer click).");
        }
        if (action.BackgroundOnly && action.Action == "select_item" && ActionInvoker.ClosesByClick(element))
        {
            return BackgroundRefusal("backgroundOnly: this drop-down list closes with a pointer click.");
        }
        if (action.Action is "drag_to" or "right_click" or "double_click")
        {
            if (PointCheck(automation, node, element)() is { } refused) return refused;
            if (action.Action == "drag_to" && PointCheck(automation, additional[0], extras[0])() is { } dropRefused) return dropRefused;
        }
        FlaUI.Core.WindowsAPI.VirtualKeyShort[]? parsedChord = null;
        if (action.Action == "key_chord")
        {
            if (!KeyboardChordParser.TryParse(action.Text, out parsedChord, out string? parseError)) return OperationResult.Failure(parseError!);
            if (FocusedElementReader.WebView2EvidenceFor(automation, element) is { Count: > 0 } evidence) return OperationResult.Failure(ActionInvoker.WebView2InputRefusal("The target", evidence, canOverride: false));
        }
        // An ordinary action takes the focus, as UI Automation does by default; a background-only one never does.
        Action<AutomationElement> focus = action.BackgroundOnly ? static _ => { } : UiaClient.FocusBeforePattern;
        bool usesPointer = action.Action is "drag_to" or "right_click" or "double_click" ||
            (action.Action == "activate" && invoke is null && toggle is null);
        if (RaisedGate.Open(
                RaisedCheck,
                RaisedGate.ApproachOf(action.Action, action.BackgroundOnly, usesPointer),
                [node.Window, .. additional.Select(other => other.Window)],
                static window => NativeWindowFocusBackend.Instance.IsIconic(new IntPtr(window)),
                // Best effort for every action: a focus that must succeed is the action's own, after the callback.
                () => UiaClient.FocusBeforePattern(element),
                beforeDispatch) is { } raisedRefusal)
        {
            return raisedRefusal;
        }

        switch (action.Action)
        {
            case "activate":
                if (invoke is not null) { focus(element); invoke.Invoke(); }
                else if (toggle is not null) { focus(element); toggle.Toggle(); }
                else if (ClickNode(automation, node, element, ClickStyle.Primary) is { } refused) return refused;
                break;
            case "set_value": focus(element); element.Patterns.Value.Pattern.SetValue(action.Text!); break;
            case "select": focus(element); element.Patterns.SelectionItem.Pattern.Select(); break;
            case "select_many":
                focus(element);
                element.Patterns.SelectionItem.Pattern.Select();
                foreach (AutomationElement other in extras) { focus(other); other.Patterns.SelectionItem.Pattern.AddToSelection(); }
                break;
            case "select_item":
                return ActionInvoker.SelectPinnedItem(
                    element, action.ItemName!, focus,
                    () => ActionInvoker.SelectionGuard(new IntPtr(node.Window.Handle), node.Window.ProcessId));
            case "expand": focus(element); element.Patterns.ExpandCollapse.Pattern.Expand(); break;
            case "collapse": focus(element); element.Patterns.ExpandCollapse.Pattern.Collapse(); break;
            case "scroll_into_view": element.Patterns.ScrollItem.Pattern.ScrollIntoView(); break;
            case "scroll":
                focus(element);
                element.Patterns.Scroll.Pattern.Scroll(ScrollAmount.NoAmount,
                action.Text == "up" ? ScrollAmount.LargeDecrement : ScrollAmount.LargeIncrement); break;
            case "focus": element.Focus(); break;
            case "key_chord":
                element.Focus();
                if (!element.Properties.HasKeyboardFocus.ValueOrDefault) return OperationResult.Failure("Focus was not acquired.");
                if (FocusedElementReader.WebView2EvidenceFor(automation, element) is { Count: > 0 } liveEvidence) return OperationResult.Failure(ActionInvoker.WebView2InputRefusal("The target", liveEvidence, canOverride: false));
                ActionInvoker.DispatchKeyboardChord(parsedChord!); break;
            case "right_click": if (ClickNode(automation, node, element, ClickStyle.RightClick) is { } rightRefused) return rightRefused; break;
            case "double_click": if (ClickNode(automation, node, element, ClickStyle.DoubleClick) is { } doubleRefused) return doubleRefused; break;
            case "drag_to":
                Point from = Center(node); Point to = Center(additional[0]);
                List<Point> moves = new(DragSteps);
                for (int i = 1; i <= DragSteps; i++)
                {
                    moves.Add(new Point(from.X + (to.X - from.X) * i / DragSteps, from.Y + (to.Y - from.Y) * i / DragSteps));
                }
                DragTiming timing = new(DragSettleMs, HoldMs: 0, DragStepDelayMs, DragSettleMs);
                Func<OperationResult?> pressCheck = PointCheck(automation, node, element);
                Func<OperationResult?> dropCheck = PointCheck(automation, additional[0], extras[0]);
                if (PointerDispatch.Guarded(
                    () => pressCheck() ?? dropCheck(),
                    revalidate => PointerDispatch.Drag(
                        from, moves, timing, revalidate,
                        releaseCheck: actual => ActionInvoker.ReleaseRefusal(
                            actual, node.Window.ProcessId, allowOutOfWindow: false,
                            ActionInvoker.RootWindowOwner, recipientRefusal: null))) is { } dragRefused)
                {
                    return dragRefused;
                }
                break;
            default: return OperationResult.Failure("Unsupported action.");
        }
        return OperationResult.Ok();
    }

    // The element is returned only when the target is Found.
    private static (TargetState State, AutomationElement? Element) Resolve(UIA3Automation automation, SceneElement expected)
    {
        if (string.IsNullOrEmpty(expected.Identity)) return (TargetState.Gone, null);
        if (!WindowGeometry.TryValidate(expected.Window, out _)) return (TargetState.Changed, null);
        // Closed before anything acts; a silent window leaves by an exception, with nothing sent.
        IntPtr handle = new(expected.Window.Handle);
        using WindowReadGuard guard = new(handle, expected.Window.ProcessId);
        AutomationElement? current = FindByIdentity(guard.Read(() => automation.FromHandle(handle)), expected.Identity);
        if (current is null) return (TargetState.Gone, null);
        try
        {
            TargetState state = Compare(expected, Read(current, expected.Window, expected.Ref));
            return (state, state == TargetState.Found ? current : null);
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            return (TargetState.Gone, null);
        }
    }

    private static AutomationElement? FindByIdentity(AutomationElement root, string identity)
    {
        Queue<AutomationElement> queue = new();
        queue.Enqueue(root);
        int count = 0;
        while (queue.Count > 0 && ++count <= UiaDefaults.MaxTraversalNodes)
        {
            AutomationElement current = queue.Dequeue();
            try
            {
                if (string.Join(".", SafeUiaProperties.GetRuntimeId(current)) == identity) return current;
                foreach (AutomationElement child in SafeUiaProperties.GetChildren(current)) queue.Enqueue(child);
            }
            catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
            {
                // Transient element disappearance or unsupported properties during traversal should not abort resolution.
            }
        }
        return null;
    }

    /// <summary>Whether a live element still is the observed one; disabled only when nothing else differs.</summary>
    internal static TargetState Compare(SceneElement expected, SceneElement actual)
    {
        bool same = actual.Name == expected.Name && actual.Role == expected.Role && actual.Value == expected.Value &&
            actual.Bounds == expected.Bounds && actual.Selected == expected.Selected &&
            actual.ToggleState == expected.ToggleState && actual.StateHash == expected.StateHash;
        if (!same) return TargetState.Changed;
        return actual.Enabled ? TargetState.Found : TargetState.Disabled;
    }

    /// <summary>The refusal of a background-only action no UI Automation pattern can do.</summary>
    internal static OperationResult BackgroundRefusal(string message) => OperationResult.FailureWith(
        message, new { code = ActionInvoker.BackgroundUnsupportedCode, retryable = false });

    internal static OperationResult Refusal(
        TargetState state, string staleMessage, string disabledMessage = TargetDisabledMessage) =>
        state == TargetState.Disabled
            ? OperationResult.FailureWith(disabledMessage, new { code = TargetDisabledCode })
            : OperationResult.Failure(staleMessage);

    /// <summary>The refusal for a target other than the main one, such as a drag destination.</summary>
    internal static OperationResult AdditionalRefusal(TargetState state) =>
        Refusal(state, StaleAdditionalTargetMessage, DisabledAdditionalTargetMessage);

    private static Point Center(SceneElement node) => new(node.Bounds.Left + node.Bounds.Width / 2, node.Bounds.Top + node.Bounds.Height / 2);

    // The host window is read once, here: walking the ancestors takes long, and
    // the returned check runs again between the settle and the press.
    private static Func<OperationResult?> PointCheck(
        UIA3Automation automation, SceneElement node, AutomationElement element)
    {
        long hostRoot = ElementPointer.HostRoot(automation, element);
        Point center = Center(node);
        return () => WindowGeometry.TryValidate(node.Window, out string? error)
            ? ElementPointer.Refusal(
                node.Bounds.Width, node.Bounds.Height, center, hostRoot, node.Window.Handle,
                () => ElementPointer.PointReaches(automation, element, center))
            : OperationResult.Failure(error!);
    }

    private static OperationResult? ClickNode(
        UIA3Automation automation, SceneElement node, AutomationElement element, ClickStyle style) =>
        PointerDispatch.Guarded(
            PointCheck(automation, node, element),
            revalidate => PointerDispatch.Click(Center(node), style, revalidate: revalidate));

    /// <summary>Cuts a text at <see cref="MaximumText"/>; <paramref name="fullLength"/> is set only when it was cut.</summary>
    internal static string? Clip(string? value, out int? fullLength)
    {
        fullLength = value?.Length > MaximumText ? value.Length : null;
        return fullLength is null ? value : value![..MaximumText];
    }
}

/// <summary>What became of an observed target when it is looked up again.</summary>
internal enum TargetState
{
    Found,
    Gone,
    Changed,
    Disabled,
}
