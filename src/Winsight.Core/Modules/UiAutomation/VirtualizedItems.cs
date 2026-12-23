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
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Patterns;
using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Items that a virtualizing container has not displayed yet: the ItemContainer
/// pattern returns them, but they accept no other pattern until they are realized.
/// </summary>
internal static class VirtualizedItems
{
    public static bool CanHideItems(AutomationElement container) =>
        SafeUiaProperties.Read(() =>
            container.FrameworkType == FrameworkType.Wpf && container.Patterns.ItemContainer.IsSupported);

    /// <summary>
    /// Call <paramref name="stop"/> on every item, displayed or not, until it returns true.
    /// False when the budget or a failure ended the listing before that.
    /// </summary>
    public static bool Visit(AutomationElement container, TraversalBudget budget, Func<AutomationElement, bool> stop)
    {
        try
        {
            IItemContainerPattern pattern = container.Patterns.ItemContainer.Pattern;
            AutomationElement? item = null;
            while ((item = WindowReadGuard.Watch(() => pattern.FindItemByProperty(item, null, null))) is not null)
            {
                if (!budget.TryStep())
                {
                    return false;
                }
                if (stop(item))
                {
                    break;
                }
            }
            return true;
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            // WPF throws InvalidOperationException when asked for the item after a null entry.
            return false;
        }
    }

    public static bool HoldsMoreThan(AutomationElement container, int count, TraversalBudget budget)
    {
        if (!CanHideItems(container))
        {
            return false;
        }

        var seen = 0;
        Visit(container, budget, _ => ++seen > count);
        return seen > count;
    }

    public static AutomationElement? FindByName(AutomationElement container, string name) =>
        WindowReadGuard.Watch(() => container.Patterns.ItemContainer.Pattern.FindItemByProperty(
            null, container.Automation.PropertyLibrary.Element.Name, name));

    // WPF offers the pattern for an item as long as it does not display it, even when the application created
    // the container itself and the item answers. An unreadable item counts as hidden.
    public static bool IsHidden(AutomationElement item) =>
        SafeUiaProperties.Read(() => item.Patterns.VirtualizedItem.IsSupported, true);

    /// <summary>
    /// True for an item that the application collapses. Only an item that has been shown can tell: until then, a valid
    /// one is out of the control view as well.
    /// </summary>
    public static bool IsWithheld(AutomationElement item) =>
        !IsHidden(item) && !SafeUiaProperties.GetIsControlElement(item);

    /// <summary>Realize a hidden item. False when it is still hidden after the wait.</summary>
    public static bool Show(AutomationElement item, int timeoutMs = UiaDefaults.RealizeTimeoutMs)
    {
        if (!IsHidden(item))
        {
            return true;
        }

        // Kept here: the filter below runs while the guard is still suspended.
        WindowReadGuard? open = WindowReadGuard.Current;
        try
        {
            // WPF may have created the item since the check, which removes the pattern.
            WindowReadGuard.Suspend(() => item.Patterns.VirtualizedItem.PatternOrDefault?.Realize());
        }
        catch (Exception ex) when (open is not null && UiaFailures.IsTimeout(ex))
        {
            // A silent window leaves as such; taken as an ignorable failure, the item would pass for missing.
            open.After(open.Now, ex);
            throw;
        }
        // WPF can realize the item after the call has returned.
        Stopwatch waited = Stopwatch.StartNew();
        while (IsHidden(item))
        {
            if (waited.ElapsedMilliseconds >= timeoutMs)
            {
                // An item that answers can be selected, whatever it still claims.
                return SafeUiaProperties.GetIsEnabled(item);
            }
            Thread.Sleep(UiaDefaults.RealizePollIntervalMs);
        }
        return true;
    }

    public static ScrollPosition? ReadScrollPosition(AutomationElement container) =>
        SafeUiaProperties.Read<ScrollPosition?>(() =>
            container.Patterns.Scroll.PatternOrDefault is { } scroll
                ? new ScrollPosition(
                    scroll.HorizontalScrollPercent.ValueOrDefault, scroll.VerticalScrollPercent.ValueOrDefault)
                : null);

    public static void RestoreScrollPosition(AutomationElement container, ScrollPosition? position)
    {
        if (position is not { } previous)
        {
            return;
        }

        try
        {
            container.Patterns.Scroll.PatternOrDefault?.SetScrollPercent(previous.Horizontal, previous.Vertical);
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            // A control that cannot scroll refuses the call; the selection result matters more.
        }
    }

    /// <summary>Both scroll percentages; an axis that cannot scroll reads as the value that leaves it unchanged.</summary>
    internal readonly record struct ScrollPosition(double Horizontal, double Vertical);
}
