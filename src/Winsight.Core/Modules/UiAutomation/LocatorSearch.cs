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

using FlaUI.Core.Definitions;
using Winsight.Core.Models;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>The reads a locator search makes on a node. Each one throws when the provider fails.</summary>
internal sealed record NodeReads<TNode>(
    Func<TNode, ControlType> ControlType,
    Func<TNode, long> WindowHandle,
    Func<TNode, string> AutomationId,
    Func<TNode, string> Name,
    Func<TNode, string> ClassName,
    Func<TNode, string?> Value,
    Func<TNode, TNode[]> Children);

/// <summary>
/// Matches the nodes of a walk against a locator, reading only what the locator
/// needs. A failed read is recorded in the walk's health, so a node that could
/// not be compared never counts as proof that nothing else matches.
/// </summary>
internal sealed class LocatorSearch<TNode>(
    NodeReads<TNode> reads,
    ElementLocator target,
    Func<long, long> rootOf,
    TraversalBudget budget,
    WalkHealth health)
{
    /// <summary>
    /// Whether to walk below the node, and whether it matches. A separate window,
    /// or a node that cannot be told from one, is left to its own walk.
    /// </summary>
    public (bool Enter, bool Match) Visit(TNode element, long rootHandle)
    {
        if (!TryRead(reads.ControlType, element, out ControlType controlType)) return (false, false);
        if (controlType == ControlType.Window && (!TryRead(reads.WindowHandle, element, out long handle) ||
            NestedWindowRule.IsSeparateRoot(handle, rootHandle, rootOf)))
        {
            return (false, false);
        }
        return (true, IsMatch(element, controlType.ToString()));
    }

    private bool IsMatch(TNode element, string role)
    {
        bool needsName = !string.IsNullOrEmpty(target.Name) || !string.IsNullOrEmpty(target.NameContains);
        string name = string.Empty;
        string className = string.Empty;
        if (!TryRead(reads.AutomationId, element, out string automationId) ||
            (needsName && !TryRead(reads.Name, element, out name)) ||
            (!string.IsNullOrEmpty(target.ClassName) && !TryRead(reads.ClassName, element, out className)))
        {
            return false;
        }
        if (string.IsNullOrEmpty(target.DescendantText))
        {
            return LocatorMatcher.Matches(target, automationId, name, className, role);
        }
        // The subtree is searched only for an element the other criteria accept.
        return LocatorMatcher.Matches(target with { DescendantText = null }, automationId, name, className, role) &&
            HasDescendantText(element, target.DescendantText);
    }

    private bool HasDescendantText(TNode element, string wanted) =>
        DescendantTextSearch.Find(
            element,
            Children,
            Texts,
            wanted,
            UiaDefaults.MaxDescendantTextDepth,
            UiaDefaults.MaxTraversalNodes,
            health.Truncate) is not null;

    // One search may read thousands of nodes, so it watches the time budget itself.
    private TNode[] Children(TNode node) =>
        !budget.IsTimeExceeded() && TryRead(reads.Children, node, out TNode[] children) ? children : [];

    private IEnumerable<string?> Texts(TNode node)
    {
        if (budget.IsTimeExceeded()) yield break;
        if (TryRead(reads.Name, node, out string name)) yield return name;
        if (TryRead(reads.Value, node, out string? value)) yield return value;
    }

    private bool TryRead<T>(Func<TNode, T> read, TNode node, out T value) =>
        health.TryReadTolerant(() => read(node), out value);
}
