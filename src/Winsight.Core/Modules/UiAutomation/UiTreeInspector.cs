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

using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Walks the UIA tree of a process window into a serializable node tree.
/// Optional filters prune the result to matching nodes and their ancestors,
/// which keeps the payload small on large applications.
/// </summary>
public sealed class UiTreeInspector
{
    public const int DefaultMaxDepth = 5;
    public const int MaxAllowedDepth = 20;

    /// <summary>
    /// Inspect the topmost window of the process that is not a transient
    /// overlay (an open tooltip or menu is skipped), the process main window
    /// when <paramref name="mainWindow"/> is set, or the first window whose
    /// title contains <paramref name="windowTitle"/>, down to
    /// <paramref name="maxDepth"/>. When <paramref name="controlTypeFilter"/>
    /// or <paramref name="nameContainsFilter"/> is set, branches without any
    /// matching node are pruned (the root is always kept).
    /// </summary>
    public UiElementNode Inspect(
        int processId,
        int maxDepth = DefaultMaxDepth,
        string? windowTitle = null,
        string? controlTypeFilter = null,
        string? nameContainsFilter = null,
        bool mainWindow = false,
        TimeSpan? timeBudget = null,
        TimeProvider? timeProvider = null)
    {
        if (maxDepth < 0 || maxDepth > MaxAllowedDepth)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxDepth),
                $"maxDepth must be between 0 and {MaxAllowedDepth}.");
        }

        using UIA3Automation automation = UiaClient.Create();
        WalkHealth health = new();
        IReadOnlyList<WindowRoot> windows =
            ElementFinder.ResolveWindows(automation, processId, windowTitle, health);

        // The window is there: it did not answer.
        if (health.NotResponding is { } silent &&
            ElementFinder.LacksPreferredWindow(processId, windowTitle, windows, mainWindow))
        {
            throw silent;
        }
        if (windows.Count == 0)
        {
            string scope = string.IsNullOrEmpty(windowTitle)
                ? string.Empty
                : $" with a title containing \"{windowTitle}\"";
            throw new InvalidOperationException(
                $"No top-level window found for process {processId}{scope}.");
        }

        List<(IntPtr Handle, string Title)> handles = windows.Select(w => (w.Handle, w.Title)).ToList();
        IntPtr chosen = (mainWindow && string.IsNullOrEmpty(windowTitle)
            ? NativeWindowEnumerator.PreferMainWindow(processId, handles)
            : NativeWindowEnumerator.PreferPrimary(handles))[0].Handle;
        TraversalBudget budget = timeBudget is TimeSpan explicitBudget
            ? new TraversalBudget(explicitBudget, UiaDefaults.MaxTraversalNodes, timeProvider)
            : TraversalBudget.FromEnvironment(UiaDefaults.MaxTraversalNodes, timeProvider);
        WalkHealth reads = new();
        UiElementNode root;
        using (new WindowReadGuard(chosen, processId, reads))
        {
            root = BuildNode(windows.First(w => w.Handle == chosen).Element, depth: 0, maxDepth, budget);
        }

        bool hasFilter = !string.IsNullOrEmpty(controlTypeFilter)
            || !string.IsNullOrEmpty(nameContainsFilter);
        UiElementNode result = hasFilter
            ? Prune(root, controlTypeFilter, nameContainsFilter) ?? root with { Children = Array.Empty<UiElementNode>() }
            : root;
        string? reason = budget.TruncationReason ?? (reads.Complete ? null : TraversalTruncationReasons.ComError);
        return reason is null ? result : result with { Truncated = true, TruncationReason = reason };
    }

    private static UiElementNode BuildNode(
        AutomationElement element,
        int depth,
        int maxDepth,
        TraversalBudget budget)
    {
        if (!budget.TryStep())
        {
            if (budget.TruncationReason == TraversalTruncationReasons.NodeLimit)
            {
                throw new InvalidOperationException(
                    $"UI Automation traversal exceeded {UiaDefaults.MaxTraversalNodes} nodes while inspecting the tree. " +
                    "Use maxDepth, controlType, nameContains, or windowTitle to narrow the request.");
            }
            return BuildLeafSnapshot(element);
        }

        IReadOnlyList<UiElementNode> children;
        if (depth >= maxDepth || budget.IsTimeExceeded())
        {
            children = Array.Empty<UiElementNode>();
        }
        else
        {
            AutomationElement[] childElements = SafeChildren(element);
            List<UiElementNode> childNodes = new(childElements.Length);
            for (var i = 0; i < childElements.Length; i++)
            {
                if (budget.IsTimeExceeded())
                {
                    break;
                }
                childNodes.Add(BuildNode(childElements[i], depth + 1, maxDepth, budget));
            }
            children = childNodes;
        }

        return BuildSnapshotWithChildren(element, children);
    }

    private static UiElementNode BuildLeafSnapshot(AutomationElement element) =>
        BuildSnapshotWithChildren(element, Array.Empty<UiElementNode>());

    internal static UiElementNode BuildSnapshotWithChildren(
        AutomationElement element,
        IReadOnlyList<UiElementNode> children)
    {
        (string automationId, string name, string controlType, string className) = SafeSnapshot(element);
        System.Drawing.Rectangle rect = SafeBoundingRectangle(element);
        return new UiElementNode(
            AutomationId: automationId,
            Name: name,
            ControlType: controlType,
            ClassName: className,
            IsEnabled: SafeReadIsEnabled(element),
            IsVisible: !SafeReadIsOffscreen(element),
            Value: ReadValue(element),
            X: rect.X,
            Y: rect.Y,
            Width: rect.Width,
            Height: rect.Height,
            Children: children);
    }

    private static (string AutomationId, string Name, string ControlType, string ClassName) SafeSnapshot(
        AutomationElement element) => (
            SafeUiaProperties.GetAutomationId(element),
            SafeUiaProperties.GetName(element),
            SafeUiaProperties.GetControlType(element).ToString(),
            SafeUiaProperties.GetClassName(element));

    private static bool SafeReadIsEnabled(AutomationElement element) =>
        SafeUiaProperties.GetIsEnabled(element, fallback: false);

    private static bool SafeReadIsOffscreen(AutomationElement element) =>
        SafeUiaProperties.GetIsOffscreen(element, fallback: false);

    private static System.Drawing.Rectangle SafeBoundingRectangle(AutomationElement element) =>
        SafeUiaProperties.GetBoundingRectangle(element);

    private static string? ReadValue(AutomationElement element) =>
        SafeUiaProperties.GetIsPassword(element) ? null : SafeUiaProperties.GetValue(element);

    private static AutomationElement[] SafeChildren(AutomationElement element) =>
        SafeUiaProperties.GetChildren(element);

    /// <summary>
    /// Keep a node when it matches the filters or when any descendant does;
    /// returns null for fully pruned branches.
    /// </summary>
    private static UiElementNode? Prune(
        UiElementNode node,
        string? controlTypeFilter,
        string? nameContainsFilter)
    {
        List<UiElementNode> keptChildren = node.Children
            .Select(child => Prune(child, controlTypeFilter, nameContainsFilter))
            .Where(child => child is not null)
            .Select(child => child!)
            .ToList();

        bool selfMatches = MatchesFilters(node, controlTypeFilter, nameContainsFilter);
        if (!selfMatches && keptChildren.Count == 0)
        {
            return null;
        }
        return node with { Children = keptChildren };
    }

    private static bool MatchesFilters(
        UiElementNode node,
        string? controlTypeFilter,
        string? nameContainsFilter)
    {
        if (!string.IsNullOrEmpty(controlTypeFilter) &&
            !string.Equals(node.ControlType, controlTypeFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(nameContainsFilter) &&
            !node.Name.Contains(nameContainsFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }
}
