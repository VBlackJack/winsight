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
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Winsight.Core.Models;
using Winsight.Core.Modules.Clipboard;
using FlaUIControlType = FlaUI.Core.Definitions.ControlType;

namespace Winsight.Core.Modules.UiAutomation;

public sealed partial class ActionInvoker
{
    /// <summary>
    /// Select an item by its visible text inside a located container
    /// (ComboBox, ListBox/List, Tab). Other containers fall back to a
    /// descendant search for an element exposing the SelectionItem pattern.
    /// </summary>
    public OperationResult SelectItem(
        int processId,
        ElementLocator locator,
        string itemName,
        string? windowTitle = null)
    {
        ArgumentNullException.ThrowIfNull(itemName);
        return SelectItem(processId, locator, ItemNameMatcher.Exact(itemName), windowTitle);
    }

    /// <summary>
    /// Select the item whose accessible name satisfies <paramref name="matcher"/>
    /// inside a located container. An exact name keeps the historical
    /// first-match behavior; a substring or pattern must match exactly one
    /// item, otherwise the call fails and lists the matching names. On success
    /// the data carries the full name of the selected item.
    /// </summary>
    public OperationResult SelectItem(
        int processId,
        ElementLocator locator,
        ItemNameMatcher matcher,
        string? windowTitle = null)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        if (CheckInputIntegrity(processId, out _) is { } blocked)
        {
            return blocked;
        }
        using DesktopInputLease desktopLease = DesktopInputLease.Acquire();
        lock (DesktopInputGate)
        {
            using UIA3Automation automation = UiaClient.Create();
            ElementSearchResult search = ElementFinder.FindSingle(automation, processId, locator, windowTitle);
            if (!search.Found)
            {
                return OperationResult.FailureWith(search.Error!, search.Candidates);
            }

            AutomationElement container = search.Element!;
            ScrollIntoViewIfOffscreen(container);
            string controlType = container.Properties.ControlType.ValueOrDefault.ToString();

            try
            {
                return SelectIn(container, matcher, UiaClient.FocusBeforePattern);
            }
            catch (COMException ex)
            {
                return OperationResult.Failure(
                    $"Selection of the item {matcher.Description} failed in {controlType} ({ex.Message}).");
            }
        }
    }

    /// <summary>
    /// True for a drop-down list that FlaUI closes with a real click: an editable
    /// WinForms one. The framework's own lists never offer <c>select_item</c> to the
    /// scene driver, but a third-party control may.
    /// </summary>
    internal static bool ClosesByClick(AutomationElement container) =>
        container.Properties.ControlType.ValueOrDefault == FlaUIControlType.ComboBox &&
        container.FrameworkType == FrameworkType.WinForms &&
        container.AsComboBox().IsEditable;

    /// <param name="container">The located container.</param>
    /// <param name="itemName">The exact name of the item.</param>
    /// <param name="focus">Called on the element that receives the pattern call, just before it; does nothing for a background-only action.</param>
    internal static OperationResult SelectPinnedItem(
        AutomationElement container, string itemName, Action<AutomationElement> focus) =>
        SelectIn(container, ItemNameMatcher.Exact(itemName), focus);

    private static OperationResult SelectIn(
        AutomationElement container, ItemNameMatcher matcher, Action<AutomationElement> focus) =>
        container.Properties.ControlType.ValueOrDefault.ToString() switch
        {
            "ComboBox" => SelectInComboBox(container, matcher, focus),
            "List" => SelectInListBox(container, matcher, focus),
            "Tab" => SelectTabItem(container, matcher, focus),
            _ => SelectDescendantItem(container, matcher, focus),
        };

    private static OperationResult SelectInComboBox(
        AutomationElement container, ItemNameMatcher matcher, Action<AutomationElement> focus)
    {
        ComboBox comboBox = container.AsComboBox();
        focus(container);
        if (matcher.ExactName is { } exact)
        {
            ComboBoxItem? selected = comboBox.Select(exact);
            if (selected is null)
            {
                string available = DescribeItems(comboBox.Items.Select(i => i.Text));
                try
                {
                    comboBox.Collapse();
                }
                catch (Exception ex) when (ex is NullReferenceException || SafeUiaProperties.IsIgnorableUiaException(ex))
                {
                    // Best effort: FlaUI expects an open button that some WinForms lists lack,
                    // and the caller needs the available items more than a closed list.
                }
                return OperationResult.Failure($"Item \"{exact}\" not found in ComboBox. Available items: {available}");
            }
            // Collapse the dropdown so the popup does not linger over the UI.
            comboBox.Collapse();
            return OperationResult.OkWith(new SelectItemResult(exact));
        }

        comboBox.Expand();
        try
        {
            ComboBoxItem[] items = comboBox.Items;
            return SelectSingle(items, i => i.Text, matcher, "ComboBox", item => item.Select());
        }
        finally
        {
            comboBox.Collapse();
        }
    }

    private static OperationResult SelectInListBox(
        AutomationElement container, ItemNameMatcher matcher, Action<AutomationElement> focus)
    {
        ListBox listBox = container.AsListBox();
        if (matcher.ExactName is { } exact)
        {
            // The displayed text first, then the accessible name, which can differ for a templated
            // item: the order of FlaUI's ListBox.Select, which cannot focus the item before selecting it.
            ListBoxItem? target = listBox.Items.FirstOrDefault(
                    i => string.Equals(i.Text, exact, StringComparison.Ordinal))
                ?? container.Patterns.ItemContainer.PatternOrDefault?.FindItemByProperty(
                    null, container.Automation.PropertyLibrary.Element.Name, exact)?.AsListBoxItem();
            if (target is null)
            {
                return OperationResult.Failure(
                    $"Item \"{exact}\" not found in ListBox. Available items: {DescribeItems(listBox.Items.Select(i => i.Text))}");
            }
            focus(target);
            target.Select();
            return OperationResult.OkWith(new SelectItemResult(exact));
        }
        return SelectSingle(listBox.Items, i => i.Text, matcher, "ListBox", item =>
        {
            focus(item);
            item.Select();
        });
    }

    private static OperationResult SelectTabItem(
        AutomationElement container, ItemNameMatcher matcher, Action<AutomationElement> focus)
    {
        Tab tab = container.AsTab();
        TabItem[] tabItems = tab.TabItems;
        if (matcher.ExactName is { } exact)
        {
            TabItem? target = tabItems.FirstOrDefault(
                t => string.Equals(t.Properties.Name.ValueOrDefault, exact, StringComparison.Ordinal));
            if (target is null)
            {
                return OperationResult.Failure(
                    $"Tab item \"{exact}\" not found. Available items: {DescribeItems(tabItems.Select(t => t.Properties.Name.ValueOrDefault ?? string.Empty))}");
            }
            // FlaUI makes no call for a tab that is already selected, so the focus stays too.
            if (!target.IsSelected) focus(target);
            tab.SelectTabItem(exact);
            return OperationResult.OkWith(new SelectItemResult(exact));
        }
        return SelectSingle(
            tabItems, t => t.Properties.Name.ValueOrDefault ?? string.Empty, matcher, "Tab", item =>
            {
                focus(item);
                item.Select();
            });
    }

    private static OperationResult SelectDescendantItem(
        AutomationElement container, ItemNameMatcher matcher, Action<AutomationElement> focus)
    {
        List<(AutomationElement Element, string Name)> matches = new();
        Queue<AutomationElement> queue = new();
        queue.Enqueue(container);
        var visited = 0;
        while (queue.Count > 0)
        {
            if (++visited > UiaDefaults.MaxTraversalNodes)
            {
                return OperationResult.Failure(
                    $"Selection search exceeded {UiaDefaults.MaxTraversalNodes} nodes. Narrow the locator.");
            }

            AutomationElement current = queue.Dequeue();
            string? name = SafeReadName(current);
            if (matcher.Matches(name) && current.Patterns.SelectionItem.PatternOrDefault is not null)
            {
                if (matcher.ExactName is not null)
                {
                    focus(current);
                    current.Patterns.SelectionItem.Pattern.Select();
                    return OperationResult.OkWith(new SelectItemResult(name!));
                }
                matches.Add((current, name!));
            }
            foreach (AutomationElement child in SafeChildren(current))
            {
                queue.Enqueue(child);
            }
        }
        if (matches.Count == 1)
        {
            focus(matches[0].Element);
            matches[0].Element.Patterns.SelectionItem.Pattern.Select();
            return OperationResult.OkWith(new SelectItemResult(matches[0].Name));
        }
        return matches.Count == 0
            ? OperationResult.Failure($"No selectable descendant {matcher.Description} found in the located container.")
            : AmbiguousSelection(matcher, "the located container", matches.Select(m => m.Name));
    }

    // Substring and pattern selection is strict: the item must be unique,
    // because selecting the wrong row silently is worse than failing.
    private static OperationResult SelectSingle<TItem>(
        IReadOnlyList<TItem> items,
        Func<TItem, string> nameOf,
        ItemNameMatcher matcher,
        string containerKind,
        Action<TItem> select)
    {
        List<TItem> matches = items.Where(item => matcher.Matches(nameOf(item))).ToList();
        if (matches.Count == 1)
        {
            select(matches[0]);
            return OperationResult.OkWith(new SelectItemResult(nameOf(matches[0])));
        }
        return matches.Count == 0
            ? OperationResult.Failure(
                $"No item {matcher.Description} in {containerKind}. Available items: {DescribeItems(items.Select(nameOf))}")
            : AmbiguousSelection(matcher, containerKind, matches.Select(nameOf));
    }

    private static OperationResult AmbiguousSelection(
        ItemNameMatcher matcher,
        string containerKind,
        IEnumerable<string> names) =>
        OperationResult.Failure(
            $"Several items {matcher.Description} in {containerKind}: {DescribeItems(names)}. " +
            "Narrow itemNameContains or itemNamePattern so it matches one item.");


    private static string DescribeItems(IEnumerable<string> items)
    {
        return string.Join(", ", items.Select(i => $"\"{i}\""));
    }

}
