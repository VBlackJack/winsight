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
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Winsight.Core.Models;
using Winsight.Core.Modules.Clipboard;
using Winsight.Core.Modules.Diagnostics;
using FlaUIControlType = FlaUI.Core.Definitions.ControlType;

namespace Winsight.Core.Modules.UiAutomation;

public sealed partial class ActionInvoker
{
    private const string HiddenNamesSentence = " Items not displayed yet are compared by their accessible name";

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
                return SelectIn(
                    container, matcher, UiaClient.FocusBeforePattern,
                    () => SelectionGuard(search.Match!.WindowHandle, processId));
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
    /// <param name="watch">Opens the read guard of the window of the container, for the search of the item.</param>
    internal static OperationResult SelectPinnedItem(
        AutomationElement container, string itemName, Action<AutomationElement> focus, Func<WindowReadGuard> watch) =>
        SelectIn(container, ItemNameMatcher.Exact(itemName), focus, watch);

    /// <summary>The read guard of an item search, which records what it could not read.</summary>
    internal static WindowReadGuard SelectionGuard(IntPtr window, int processId, WindowProbes? probes = null) =>
        new(window, processId, new WalkHealth(), probes);

    internal static OperationResult SelectIn(
        AutomationElement container, ItemNameMatcher matcher, Action<AutomationElement> focus,
        Func<WindowReadGuard> watch) =>
        container.Properties.ControlType.ValueOrDefault.ToString() switch
        {
            "ComboBox" => SelectInComboBox(container, matcher, focus),
            "List" => SelectInListBox(container, matcher, focus, watch),
            "Tab" => SelectTabItem(container, matcher, focus),
            _ => Watched(watch, () => SelectDescendantItem(container, matcher, focus)),
        };

    // The first silence ends the search: a window that does not answer is not one without the item.
    private static OperationResult Watched(Func<WindowReadGuard> watch, Func<OperationResult> search)
    {
        try
        {
            using WindowReadGuard guard = watch();
            return search();
        }
        catch (TargetNotRespondingException ex)
        {
            return OperationResult.Failure(ex.Message);
        }
    }

    // Null when the search read everything it met.
    private static OperationResult? PartlyRead(string itemDescription) =>
        WindowReadGuard.Current?.Health is { Complete: false }
            ? OperationResult.Failure(
                $"A part of the container could not be read in time, so the item {itemDescription} may be there. " +
                "Try again later.")
            : null;

    // The focus and the pattern call act: no read guard is open around them.
    private static void Act(Action act) => WindowReadGuard.Suspend(act);

    private static OperationResult SelectInComboBox(
        AutomationElement container, ItemNameMatcher matcher, Action<AutomationElement> focus)
    {
        ComboBox comboBox = container.AsComboBox();
        focus(container);
        if (matcher.ExactName is { } exact)
        {
            return SelectExactInComboBox(comboBox, exact);
        }

        comboBox.Expand();
        try
        {
            ComboBoxItem[] items = comboBox.Items;
            if (VirtualizedItems.HoldsMoreThan(container, items.Length, HiddenItemBudget()))
            {
                return SelectAmongAllComboBoxItems(container, matcher);
            }
            return SelectSingle(items, i => i.Text, matcher, "ComboBox", item =>
            {
                item.Select();
                return null;
            });
        }
        finally
        {
            CollapseBestEffort(comboBox);
        }
    }

    private static OperationResult SelectExactInComboBox(ComboBox comboBox, string exact)
    {
        var selected = false;
        try
        {
            if (comboBox.Select(exact) is null)
            {
                if (!VirtualizedItems.CanHideItems(comboBox))
                {
                    return OperationResult.Failure(
                        $"Item \"{exact}\" not found in ComboBox. Available items: {DescribeItems(comboBox.Items.Select(i => i.Text))}");
                }
                HiddenSearch search = FindAmongAllItems(
                    comboBox, "ComboBox", exact, comboBox.Items, item => AsComboItem(item).Text);
                if (search.Item is null)
                {
                    return search.Failure!;
                }
                AsComboItem(search.Item).Select();
            }
            selected = true;
            // Collapse the dropdown so the popup does not linger over the UI.
            CollapseBestEffort(comboBox);
            return OperationResult.OkWith(new SelectItemResult(exact));
        }
        finally
        {
            if (!selected) CollapseBestEffort(comboBox);
        }
    }

    // The displayed items alone would let a substring or pattern that several items satisfy succeed.
    private static OperationResult SelectAmongAllComboBoxItems(AutomationElement container, ItemNameMatcher matcher)
    {
        List<(ComboBoxItem Item, string Name)> items = new();
        bool complete = VirtualizedItems.Visit(container, HiddenItemBudget(), element =>
        {
            try
            {
                ComboBoxItem item = AsComboItem(element);
                if (!VirtualizedItems.IsWithheld(item)) items.Add((item, item.Text));
            }
            catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
            {
                // An item that vanished or cannot be read is not a candidate.
            }
            return false;
        });

        if (!complete && items.Count(i => matcher.Matches(i.Name)) < 2)
        {
            return ListingIncomplete(
                $"No single item {matcher.Description} could be established in ComboBox", items.Count, "ComboBox");
        }
        return SelectSingle(
            items, i => i.Name, matcher, "ComboBox",
            candidate => SelectOnceShown(
                candidate.Item, matcher, candidate.Name, () => candidate.Item.Text, "ComboBox",
                () => candidate.Item.Select()),
            () => HiddenNamesHint(items.Any(i => VirtualizedItems.IsHidden(i.Item))));
    }

    // FlaUI has no AsComboBoxItem conversion.
    private static ComboBoxItem AsComboItem(AutomationElement element) =>
        new(element.FrameworkAutomationElement);

    private static void CollapseBestEffort(ComboBox comboBox)
    {
        try
        {
            comboBox.Collapse();
        }
        catch (Exception ex) when (ex is NullReferenceException || SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            // Best effort: FlaUI expects an open button that some WinForms lists lack,
            // and the caller needs the available items more than a closed list.
        }
    }

    private static OperationResult SelectInListBox(
        AutomationElement container, ItemNameMatcher matcher, Action<AutomationElement> focus,
        Func<WindowReadGuard> watch)
    {
        ListBox listBox = container.AsListBox();
        bool canHideItems = VirtualizedItems.CanHideItems(container);
        if (matcher.ExactName is { } exact)
        {
            if (canHideItems)
            {
                return Watched(watch, () => SelectExactInVirtualizingList(container, exact, focus));
            }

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
        ListBoxItem[] items = listBox.Items;
        return SelectSingle(items, i => i.Text, matcher, "ListBox", item =>
        {
            if (!canHideItems)
            {
                focus(item);
                item.Select();
                return null;
            }

            return KeepScrollUnlessSelected(container, () => SelectOnceShown(
                item, matcher, item.Text, () => item.Text, "ListBox",
                () =>
                {
                    focus(item);
                    item.Select();
                }));
        }, () => HiddenNamesHint(canHideItems && items.Any(VirtualizedItems.IsHidden)));
    }

    // FlaUI's ListBox.Items lists every item of a WPF list, hence the separate read of the displayed ones.
    private static OperationResult SelectExactInVirtualizingList(
        AutomationElement container, string exact, Action<AutomationElement> focus)
    {
        AutomationElement[] displayed = DisplayedListItems(container).ToArray();
        ListBoxItem? target = displayed.Select(e => e.AsListBoxItem())
            .FirstOrDefault(i => string.Equals(
                WindowReadGuard.Watch(() => i.Text), exact, StringComparison.Ordinal));
        if (target is not null)
        {
            return Select(target);
        }

        return KeepScrollUnlessSelected(container, () =>
        {
            HiddenSearch search = FindAmongAllItems(
                container, "ListBox", exact, displayed,
                item => WindowReadGuard.Watch(() => item.AsListBoxItem().Text));
            return search.Item is null ? search.Failure! : Select(search.Item.AsListBoxItem());
        });

        OperationResult Select(ListBoxItem item)
        {
            Act(() =>
            {
                focus(item);
                item.Select();
            });
            return OperationResult.OkWith(new SelectItemResult(exact));
        }
    }

    // The children of a grouped WPF list are its groups.
    private static IEnumerable<AutomationElement> DisplayedListItems(AutomationElement parent) =>
        SafeChildren(parent).SelectMany(child => SafeUiaProperties.GetControlType(child) switch
        {
            FlaUIControlType.ListItem => [child],
            FlaUIControlType.Group => DisplayedListItems(child),
            _ => [],
        });

    private static T KeepScrollUnlessSelected<T>(AutomationElement container, Func<T> select)
        where T : class?
    {
        VirtualizedItems.ScrollPosition? position = VirtualizedItems.ReadScrollPosition(container);
        var restore = true;
        try
        {
            T result = select();
            restore = result is not OperationResult { Success: true };
            return result;
        }
        catch (TargetNotRespondingException)
        {
            // Scrolling would ask the silent window again, and wait for it.
            restore = false;
            throw;
        }
        finally
        {
            if (restore) Act(() => VirtualizedItems.RestoreScrollPosition(container, position));
        }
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
                return null;
            });
    }

    private static OperationResult SelectDescendantItem(
        AutomationElement container, ItemNameMatcher matcher, Action<AutomationElement> focus)
    {
        List<(AutomationElement Element, string Name)> matches = new();
        Queue<AutomationElement> queue = new();
        List<AutomationElement> walked = new();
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
            walked.Add(current);
            string? name = SafeReadName(current);
            if (matcher.Matches(name) &&
                WindowReadGuard.Watch(() => current.Patterns.SelectionItem.PatternOrDefault) is not null)
            {
                if (matcher.ExactName is not null)
                {
                    Act(() =>
                    {
                        focus(current);
                        current.Patterns.SelectionItem.Pattern.Select();
                    });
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
            Act(() =>
            {
                focus(matches[0].Element);
                matches[0].Element.Patterns.SelectionItem.Pattern.Select();
            });
            return OperationResult.OkWith(new SelectItemResult(matches[0].Name));
        }
        if (matches.Count > 1)
        {
            return AmbiguousSelection(matcher, "the located container", matches.Select(m => m.Name));
        }
        return SelectHiddenDescendant(container, walked, matcher, focus) ?? NoSelectableDescendant(matcher);
    }

    private static OperationResult NoSelectableDescendant(ItemNameMatcher matcher, string hint = "") =>
        PartlyRead(matcher.Description) ??
        OperationResult.Failure($"No selectable descendant {matcher.Description} found in the located container.{hint}");

    /// <summary>Null when the plain "no selectable descendant" failure says it all.</summary>
    private static OperationResult? SelectHiddenDescendant(
        AutomationElement container,
        List<AutomationElement> walked,
        ItemNameMatcher matcher,
        Action<AutomationElement> focus)
    {
        if (SafeUiaProperties.Read(() => container.FrameworkType) != FrameworkType.Wpf)
        {
            return null;
        }

        List<AutomationElement> holders = walked.Where(e => CanHoldHiddenItems(e, container)).ToList();
        if (holders.Count == 0)
        {
            return null;
        }

        OperationResult? result = KeepScrollUnlessSelected(container, () => matcher.ExactName is { } exact
            ? SelectHiddenByName(holders, exact, matcher, focus)
            : SelectHiddenByMatch(holders, matcher, focus));
        if (result is not null)
        {
            return result;
        }
        bool tree = holders.Any(h =>
            SafeUiaProperties.GetControlType(h) is FlaUIControlType.Tree or FlaUIControlType.TreeItem);
        return tree
            ? NoSelectableDescendant(
                matcher,
                " Branches that are collapsed or not displayed yet were not searched; expand or scroll to the branch, then retry.")
            : null;
    }

    // Showing the children of a collapsed element would expand it.
    private static bool CanHoldHiddenItems(AutomationElement element, AutomationElement container)
    {
        bool open = ReferenceEquals(element, container)
            ? SafeUiaProperties.GetExpandCollapseState(element) != nameof(ExpandCollapseState.Collapsed)
            : SafeUiaProperties.GetControlType(element) == FlaUIControlType.TreeItem &&
              SafeUiaProperties.GetExpandCollapseState(element) == nameof(ExpandCollapseState.Expanded);
        return open && VirtualizedItems.CanHideItems(element);
    }

    private static OperationResult? SelectHiddenByName(
        List<AutomationElement> holders, string exact, ItemNameMatcher matcher, Action<AutomationElement> focus)
    {
        TraversalBudget budget = HiddenItemBudget();
        foreach (AutomationElement holder in holders)
        {
            if (!budget.TryStep())
            {
                return OperationResult.Failure(
                    $"No selectable descendant {matcher.Description} found: the search limit was reached before " +
                    $"every expanded branch was searched. {DisplayAdvice("the located container")}");
            }
            if (ShowSelectableByName(holder, exact, matcher) is not { } found)
            {
                continue;
            }
            if (!found.Shown)
            {
                return CouldNotBeDisplayed(exact, "the located container");
            }
            Act(() =>
            {
                focus(found.Item);
                found.Item.Patterns.SelectionItem.Pattern.Select();
            });
            return OperationResult.OkWith(new SelectItemResult(exact));
        }
        return null;
    }

    // Null when this holder has no selectable item of that name; Shown is false when it cannot be displayed.
    private static (AutomationElement Item, bool Shown)? ShowSelectableByName(
        AutomationElement holder, string exact, ItemNameMatcher matcher)
    {
        try
        {
            AutomationElement? item = VirtualizedItems.FindByName(holder, exact);
            if (item is null)
            {
                return null;
            }
            if (!VirtualizedItems.Show(item))
            {
                return (item, false);
            }
            return WindowReadGuard.Watch(() => item.Patterns.SelectionItem.PatternOrDefault) is not null &&
                !VirtualizedItems.IsWithheld(item) &&
                matcher.Matches(SafeUiaProperties.GetName(item))
                ? (item, true)
                : null;
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            // This container changed under the search; another one may hold the item.
            return null;
        }
    }

    private static OperationResult? SelectHiddenByMatch(
        List<AutomationElement> holders, ItemNameMatcher matcher, Action<AutomationElement> focus)
    {
        TraversalBudget budget = HiddenItemBudget();
        List<(AutomationElement Element, string Name)> matches = new();
        var checkedCount = 0;
        var complete = true;
        foreach (AutomationElement holder in holders)
        {
            complete = VirtualizedItems.Visit(holder, budget, item =>
            {
                checkedCount++;
                string name = SafeUiaProperties.GetName(item);
                if (matcher.Matches(name) && VirtualizedItems.IsHidden(item))
                {
                    matches.Add((item, name));
                }
                return false;
            });
            if (!complete)
            {
                break;
            }
        }

        if (matches.Count > 1)
        {
            return AmbiguousSelection(matcher, "the located container", matches.Select(m => m.Name));
        }
        if (!complete)
        {
            return ListingIncomplete(
                $"No single item {matcher.Description} could be established in the located container",
                checkedCount,
                "the located container");
        }
        if (matches.Count == 0)
        {
            return null;
        }

        (AutomationElement element, string listedName) = matches[0];
        if (!VirtualizedItems.Show(element))
        {
            return CouldNotBeDisplayed(listedName, "the located container");
        }
        if (WindowReadGuard.Watch(() => element.Patterns.SelectionItem.PatternOrDefault) is null)
        {
            return null;
        }
        return SelectOnceShown(
            element, matcher, listedName, () => SafeUiaProperties.GetName(element), "the located container",
            () =>
            {
                focus(element);
                element.Patterns.SelectionItem.Pattern.Select();
            });
    }

    private static TraversalBudget HiddenItemBudget() =>
        new(TimeSpan.FromMilliseconds(UiaDefaults.HiddenItemSearchLimitMs));

    private sealed record HiddenSearch(AutomationElement? Item, OperationResult? Failure);

    // Past the displayed items: by accessible name, then, when the container holds more items, one pass
    // that shows the hidden ones, because a template can display another text than the accessible name.
    private static HiddenSearch FindAmongAllItems(
        AutomationElement container,
        string containerKind,
        string exact,
        AutomationElement[] displayed,
        Func<AutomationElement, string> textOf)
    {
        TraversalBudget budget = HiddenItemBudget();
        string notFound = $"Item \"{exact}\" not found in {containerKind}";

        bool Satisfies(AutomationElement item, string text) =>
            string.Equals(text, exact, StringComparison.Ordinal) ||
            string.Equals(SafeUiaProperties.GetName(item), exact, StringComparison.Ordinal);

        // A ListBox has always accepted the exact name of a collapsed row.
        bool Withheld(AutomationElement item) => containerKind == "ComboBox" && VirtualizedItems.IsWithheld(item);

        HiddenSearch NotDisplayable() => new(null, CouldNotBeDisplayed(exact, containerKind));

        OperationResult NotAmong(IEnumerable<string> names) =>
            OperationResult.Failure($"{notFound}. Available items: {DescribeItems(names)}.");

        try
        {
            AutomationElement? named = VirtualizedItems.FindByName(container, exact);
            if (named is not null)
            {
                if (!VirtualizedItems.Show(named))
                {
                    return NotDisplayable();
                }
                if (Satisfies(named, textOf(named)) && !Withheld(named))
                {
                    return new HiddenSearch(named, null);
                }
            }
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            // The pass below looks at every item anyway.
        }

        if (!VirtualizedItems.HoldsMoreThan(container, displayed.Length, HiddenItemBudget()))
        {
            return new HiddenSearch(null, PartlyRead($"named \"{exact}\"") ?? NotAmong(displayed.Select(textOf)));
        }

        List<string> names = new();
        bool? namesAreFinal = null;
        var someNotShown = false;
        HiddenSearch? outcome = null;
        bool complete = VirtualizedItems.Visit(container, budget, item =>
        {
            try
            {
                var shown = true;
                if (namesAreFinal != true && VirtualizedItems.IsHidden(item))
                {
                    (string Name, string Text)? before = namesAreFinal is null
                        ? (SafeUiaProperties.GetName(item), textOf(item))
                        : null;
                    // The rows of a closed group cannot be shown: waiting for each would use up the time limit.
                    shown = VirtualizedItems.Show(
                        item, someNotShown ? UiaDefaults.RealizePollIntervalMs : UiaDefaults.RealizeTimeoutMs);
                    someNotShown |= !shown;
                    // An item already known by the text it shows means the others are too. Both must be
                    // equal: WPF remembers the text of an item that was displayed and read earlier.
                    if (shown && before is { } listed)
                    {
                        namesAreFinal = listed.Name == listed.Text &&
                            listed == (SafeUiaProperties.GetName(item), textOf(item));
                    }
                }

                if (Withheld(item))
                {
                    return false;
                }
                string text = shown ? textOf(item) : SafeUiaProperties.GetName(item);
                names.Add(text);
                if (Satisfies(item, text))
                {
                    if (!VirtualizedItems.Show(item))
                    {
                        outcome = NotDisplayable();
                    }
                    else if (Satisfies(item, textOf(item)) && !Withheld(item))
                    {
                        outcome = new HiddenSearch(item, null);
                    }
                }
            }
            catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
            {
                // An item that vanished or cannot be read is not a candidate.
            }
            return outcome is not null;
        });

        if (outcome is not null)
        {
            return outcome;
        }
        if (PartlyRead($"named \"{exact}\"") is { } lost)
        {
            return new HiddenSearch(null, lost);
        }
        OperationResult failure = complete
            ? NotAmong(names)
            : ListingIncomplete(notFound, names.Count, containerKind);
        // An incomplete listing already ends with the advice.
        string advice = complete && someNotShown ? $" {DisplayAdvice(containerKind)}" : string.Empty;
        return new HiddenSearch(
            null,
            namesAreFinal == true || someNotShown
                ? failure with { Error = $"{failure.Error}{HiddenNamesSentence}.{advice}" }
                : failure);
    }

    private static string HiddenNamesHint(bool anyHidden) =>
        anyHidden ? $".{HiddenNamesSentence}; an exact itemName also searches their displayed text." : string.Empty;

    // A combo box is closed again before the answer leaves, so its list has to be opened first.
    private static string DisplayAdvice(string containerKind) =>
        containerKind == "ComboBox"
            ? "Open the list, scroll it until the item is displayed, then retry with its exact itemName."
            : "Expand its group or scroll until the item is displayed, then retry.";

    private static OperationResult ListingIncomplete(string lead, int checkedCount, string containerKind) =>
        OperationResult.Failure(
            $"{lead}: only the first {checkedCount} items could be checked. {DisplayAdvice(containerKind)}");

    private static OperationResult CouldNotBeDisplayed(string name, string containerKind) =>
        OperationResult.Failure(
            $"Item \"{name}\" in {containerKind} could not be displayed. {DisplayAdvice(containerKind)}");

    // What a hidden item shows can differ from what it was listed as, so it is checked again.
    private static OperationResult SelectOnceShown(
        AutomationElement item,
        ItemNameMatcher matcher,
        string listedName,
        Func<string> readName,
        string containerKind,
        Action select)
    {
        if (!VirtualizedItems.Show(item))
        {
            return CouldNotBeDisplayed(listedName, containerKind);
        }
        // Only an item that has been shown tells that the application collapses it. A ListBox has always
        // accepted a collapsed row.
        if (containerKind != "ListBox" && VirtualizedItems.IsWithheld(item))
        {
            return OperationResult.Failure(
                $"Item \"{listedName}\" in {containerKind} is kept hidden by the application.");
        }

        string shown = readName();
        if (!matcher.Matches(shown))
        {
            return OperationResult.Failure(
                $"Item \"{listedName}\" in {containerKind} shows \"{shown}\" once displayed, " +
                $"so it is not an item {matcher.Description}.");
        }
        Act(select);
        return OperationResult.OkWith(new SelectItemResult(shown));
    }

    // Substring and pattern selection is strict: the item must be unique,
    // because selecting the wrong row silently is worse than failing.
    private static OperationResult SelectSingle<TItem>(
        IReadOnlyList<TItem> items,
        Func<TItem, string> nameOf,
        ItemNameMatcher matcher,
        string containerKind,
        Func<TItem, OperationResult?> select,
        Func<string>? noMatchHint = null)
    {
        List<TItem> matches = items.Where(item => matcher.Matches(nameOf(item))).ToList();
        if (matches.Count == 1)
        {
            // Read before the selection: a read that fails after it would pass a made selection for a failure.
            string listed = nameOf(matches[0]);
            // A null result from select means the item was selected under its listed name.
            return select(matches[0]) ?? OperationResult.OkWith(new SelectItemResult(listed));
        }
        return matches.Count == 0
            ? OperationResult.Failure(
                $"No item {matcher.Description} in {containerKind}. Available items: {DescribeItems(items.Select(nameOf))}" +
                noMatchHint?.Invoke())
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
        string listed = string.Join(", ", items.Take(UiaDefaults.MaxListedItemNames).Select(i => $"\"{i}\""));
        // Counting a projection over an array or list reads no further name.
        int total = items.TryGetNonEnumeratedCount(out int known) ? known : items.Count();
        int more = total - UiaDefaults.MaxListedItemNames;
        return more > 0 ? $"{listed} and {more} more" : listed;
    }

}
