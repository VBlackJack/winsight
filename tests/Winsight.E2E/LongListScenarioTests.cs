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
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.E2E;

/// <summary>
/// select_item on items that virtualized WPF controls have not displayed yet.
/// Each scenario here changes what the control has displayed, so each one starts its own lab.
/// </summary>
[Trait("Category", "E2E")]
public class LongListScenarioTests
{
    private const string HiddenItem = "Row 55";
    private const string FocusButtonId = "LongListsFocus";
    private const int CaptureLimit = 500;
    private const double ScrollUnchanged = -1;
    private const double ScrollEnd = 100;

    [Theory]
    [InlineData("LongPlainList")]
    [InlineData("LongMemberList")]
    [InlineData("LongNamedList")]
    [InlineData("LongCombo")]
    [InlineData("LongTree")]
    [InlineData("LongGrid")]
    [InlineData("LongDeclaredCombo")]
    [InlineData("LongDeclaredTree")]
    public void A_hidden_item_is_selected_by_its_exact_name(string id)
    {
        using WpfLabSession lab = LongLists.Start();

        OperationResult result = new ActionInvoker().SelectItem(
            lab.ProcessId, new ElementLocator(AutomationId: id), HiddenItem, LongLists.Title);

        result.Success.Should().BeTrue(result.Error);
        ((SelectItemResult)result.Data!).SelectedName.Should().Be(HiddenItem);
        AssertSelected(lab, id, HiddenItem);
    }

    [Theory]
    [InlineData("LongPlainList")]
    [InlineData("LongCombo")]
    [InlineData("LongTree")]
    [InlineData("LongGrid")]
    [InlineData("LongDeclaredCombo")]
    [InlineData("LongDeclaredTree")]
    public void A_hidden_item_is_selected_by_part_of_its_name(string id)
    {
        using WpfLabSession lab = LongLists.Start();
        ItemNameMatcher.TryCreate(null, "ow 47", null, out ItemNameMatcher? matcher, out string? error)
            .Should().BeTrue(error);

        OperationResult result = new ActionInvoker().SelectItem(
            lab.ProcessId, new ElementLocator(AutomationId: id), matcher!, LongLists.Title);

        result.Success.Should().BeTrue(result.Error);
        ((SelectItemResult)result.Data!).SelectedName.Should().Be("Row 47");
        AssertSelected(lab, id, "Row 47");
    }

    [Fact]
    public void A_displayed_row_under_a_closed_group_is_selected()
    {
        using WpfLabSession lab = LongLists.Start();
        ElementLocator list = new(AutomationId: "LongGroupedList");
        ActionInvoker invoker = new();
        ItemNameMatcher.TryCreate(null, "pen 3", null, out ItemNameMatcher? matcher, out string? error)
            .Should().BeTrue(error);

        // First, while no client has read the rows yet.
        OperationResult partial = invoker.SelectItem(lab.ProcessId, list, matcher!, LongLists.Title);
        partial.Success.Should().BeTrue(partial.Error);
        AssertSelected(lab, "LongGroupedList", "Open 3");

        OperationResult exact = invoker.SelectItem(lab.ProcessId, list, "Open 2", LongLists.Title);
        exact.Success.Should().BeTrue(exact.Error);
        AssertSelected(lab, "LongGroupedList", "Open 2");
    }

    [Theory]
    [InlineData("PlainCombo")]
    [InlineData("CollapsedCombo")]
    public void An_empty_or_collapsed_entry_does_not_disturb_a_selection_by_part_of_the_name(string id)
    {
        using WpfLabSession lab = LongLists.Start();
        ItemNameMatcher.TryCreate(null, "Alph", null, out ItemNameMatcher? matcher, out string? error)
            .Should().BeTrue(error);

        OperationResult result = new ActionInvoker().SelectItem(
            lab.ProcessId, new ElementLocator(AutomationId: id), matcher!, LongLists.Title);

        result.Success.Should().BeTrue(result.Error);
        AssertSelected(lab, id, "Alpha");
    }

    // That the application collapses it is known only once the item is realized.
    [Theory]
    [InlineData("LongDeclaredCombo")]
    [InlineData("LongDeclaredTree")]
    public void A_collapsed_item_not_displayed_yet_is_refused_by_part_of_its_name(string id)
    {
        using WpfLabSession lab = LongLists.Start();
        ItemNameMatcher.TryCreate(null, "Withdr", null, out ItemNameMatcher? matcher, out string? error)
            .Should().BeTrue(error);

        OperationResult result = new ActionInvoker().SelectItem(
            lab.ProcessId, new ElementLocator(AutomationId: id), matcher!, LongLists.Title);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("Withdrawn").And.Contain("hidden by the application");
        LongLists.AssertUntouched(lab, id);
    }

    [Fact]
    public void A_row_too_far_to_search_is_selected_once_scrolled_into_view()
    {
        using WpfLabSession lab = LongLists.Start();
        using UIA3Automation automation = new();
        long window = new WindowDiscovery().List(lab.ProcessId).Single(w => w.Title == LongLists.Title).WindowHandle;
        AutomationElement? list = automation.FromHandle(new IntPtr(window))
            .FindFirstDescendant(cf => cf.ByAutomationId("HugeList"));
        list.Should().NotBeNull();
        list!.Patterns.Scroll.Pattern.SetScrollPercent(ScrollUnchanged, ScrollEnd);
        OperationResult displayed = new ElementWaiter().Wait(
            lab.ProcessId, new ElementLocator(Name: LongLists.LastHugeRow, ControlType: "Text"),
            WaitCondition.Exists, windowTitle: LongLists.Title, cancellationToken: TestContext.Current.CancellationToken);
        displayed.Success.Should().BeTrue(displayed.Error);

        OperationResult result = new ActionInvoker().SelectItem(
            lab.ProcessId, new ElementLocator(AutomationId: "HugeList"), LongLists.LastHugeRow, LongLists.Title);

        result.Success.Should().BeTrue(result.Error);
        AssertSelected(lab, "HugeList", LongLists.LastHugeRow);
    }

    // WPF remembers the text of a row shown by the first search, so that row no longer tells anything about the others.
    [Fact]
    public void A_second_hidden_item_is_found_after_a_first_one()
    {
        using WpfLabSession lab = LongLists.Start();
        ElementLocator list = new(AutomationId: "LongMemberList");
        ActionInvoker invoker = new();
        OperationResult first = invoker.SelectItem(lab.ProcessId, list, "Row 20", LongLists.Title);
        first.Success.Should().BeTrue(first.Error);

        OperationResult second = invoker.SelectItem(lab.ProcessId, list, HiddenItem, LongLists.Title);

        second.Success.Should().BeTrue(second.Error);
        AssertSelected(lab, "LongMemberList", HiddenItem);
    }

    [Fact]
    public void A_key_that_is_not_the_displayed_text_is_refused_once_displayed()
    {
        using WpfLabSession lab = LongLists.Start();
        ItemNameMatcher.TryCreate(null, "Key Row 47", null, out ItemNameMatcher? matcher, out string? error)
            .Should().BeTrue(error);

        OperationResult result = new ActionInvoker().SelectItem(
            lab.ProcessId, new ElementLocator(AutomationId: "LongMemberList"), matcher!, LongLists.Title);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("once displayed");
        LongLists.AssertState(lab, "LongMemberList", "selected=- offset=0");
    }

    [Fact]
    public void A_background_selection_of_a_hidden_item_keeps_the_keyboard_focus()
    {
        using WpfLabSession lab = LongLists.Start();
        UiaSceneDriver driver = new();
        SceneElement Element(string id) => driver.Capture(lab.ProcessId, LongLists.Title, CaptureLimit).Elements
            .Single(e => e.Locator.AutomationId == id);
        void Act(string id, string action, bool backgroundOnly, string? item = null)
        {
            SceneElement target = Element(id);
            OperationResult result = driver.Act(
                target,
                new SceneAction(
                    "o", target.Ref, action, new SceneExpectation("exists"), ItemName: item, BackgroundOnly: backgroundOnly),
                [], () => { });
            result.Success.Should().BeTrue(result.Error);
        }

        Act(FocusButtonId, "focus", backgroundOnly: false);
        Element(FocusButtonId).Focused.Should().BeTrue();

        Act("LongPlainList", "select_item", backgroundOnly: true, HiddenItem);

        Element(FocusButtonId).Focused.Should().BeTrue("a background action leaves the keyboard where it is");
        AssertSelected(lab, "LongPlainList", HiddenItem);
    }

    private static void AssertSelected(WpfLabSession lab, string id, string name) =>
        LongLists.AssertState(
            lab, id, LongLists.IsCombo(id) ? $"selected={name} open=false" : $"selected={name} offset=");
}

/// <summary>
/// Selections that must fail and leave the control as it was. None of them
/// changes anything, so they share one lab in any order.
/// </summary>
[Trait("Category", "E2E")]
public class LongListRefusalScenarioTests(LongListsFixture fixture) : IClassFixture<LongListsFixture>
{
    private const string MissingItem = "Nope";
    private static readonly TimeSpan SearchBound = TimeSpan.FromSeconds(20);

    [Fact]
    public void A_part_of_name_shared_with_hidden_items_is_refused()
    {
        ItemNameMatcher.TryCreate(null, "Row 5", null, out ItemNameMatcher? matcher, out string? error)
            .Should().BeTrue(error);

        OperationResult result = new ActionInvoker().SelectItem(
            fixture.Lab.ProcessId, new ElementLocator(AutomationId: "LongCombo"), matcher!, LongLists.Title);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("Several items");
        AssertUntouched("LongCombo");
    }

    [Theory]
    [InlineData("LongTree")]
    [InlineData("LongGrid")]
    public void A_pattern_shared_by_several_items_is_refused(string id)
    {
        OperationResult result = Select(id, null, @"^Row 4\d$");

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("Several items");
        AssertUntouched(id);
    }

    [Theory]
    [InlineData("PlainCombo", MissingItem)]
    // The collapsed entry.
    [InlineData("CollapsedCombo", "Alphabet")]
    public void A_missing_entry_of_an_ordinary_list_is_refused_with_the_entries(string id, string item)
    {
        OperationResult result = Select(id, item);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(item).And.EndWith("\"Alpha\", \"Beta\".");
        AssertUntouched(id);
    }

    [Theory]
    [InlineData("LongPlainList", MissingItem, "and 10 more")]
    [InlineData("LongMemberList", MissingItem, "and 10 more")]
    [InlineData("LongCombo", MissingItem, "and 10 more")]
    // The rows of the closed group cannot be displayed, and are listed all the same.
    [InlineData("LongGroupedList", MissingItem, "Closed 12")]
    // One of them, by the text it would show.
    [InlineData("LongGroupedList", "Closed 5", "Expand its group")]
    // An item that the application collapses.
    [InlineData("LongDeclaredCombo", "Withdrawn", "not found")]
    [InlineData("LongDeclaredTree", "Withdrawn", "No selectable descendant")]
    [InlineData("LongTree", MissingItem, "collapsed")]
    // A child of the collapsed node.
    [InlineData("LongTree", "Old 3", "collapsed")]
    public void A_missing_item_leaves_the_control_as_it_was(string id, string item, string explanation)
    {
        OperationResult result = Select(id, item);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(item).And.Contain(explanation);
        AssertUntouched(id);
    }

    [Fact]
    public void A_search_too_long_to_finish_gives_up_and_asks_to_scroll()
    {
        Stopwatch elapsed = Stopwatch.StartNew();

        OperationResult result = Select("HugeList", LongLists.LastHugeRow);

        elapsed.Elapsed.Should().BeLessThan(SearchBound);
        result.Success.Should().BeFalse();
        result.Error.Should().ContainEquivalentOf("scroll");
        AssertUntouched("HugeList");
    }

    private OperationResult Select(string id, string item) => new ActionInvoker().SelectItem(
        fixture.Lab.ProcessId, new ElementLocator(AutomationId: id), item, LongLists.Title);

    private OperationResult Select(string id, string? contains, string? pattern)
    {
        ItemNameMatcher.TryCreate(null, contains, pattern, out ItemNameMatcher? matcher, out string? error)
            .Should().BeTrue(error);
        return new ActionInvoker().SelectItem(
            fixture.Lab.ProcessId, new ElementLocator(AutomationId: id), matcher!, LongLists.Title);
    }

    private void AssertUntouched(string id) => LongLists.AssertUntouched(fixture.Lab, id);
}

/// <summary>One lab with the long lists open, for scenarios that change nothing in it.</summary>
public sealed class LongListsFixture : IDisposable
{
    internal WpfLabSession Lab { get; } = LongLists.Start();

    public void Dispose() => Lab.Dispose();
}

/// <summary>The long-lists window of the WPF lab.</summary>
internal static class LongLists
{
    public const string Title = "Winsight Lab - Long lists";
    public const string LastHugeRow = "Row 5000";

    private const int StateTimeoutMs = 3000;

    public static WpfLabSession Start()
    {
        WpfLabSession lab = WpfLabSession.Start("--long-lists");
        // The window opens after the main one has rendered.
        OperationResult opened = new ElementWaiter().Wait(
            lab.ProcessId, new ElementLocator(AutomationId: "LongListsFocus"), WaitCondition.Exists, windowTitle: Title);
        if (!opened.Success)
        {
            lab.Dispose();
        }
        opened.Success.Should().BeTrue(opened.Error);
        return lab;
    }

    public static void AssertUntouched(WpfLabSession lab, string id) =>
        AssertState(lab, id, IsCombo(id) ? "selected=- open=false" : "selected=- offset=0");

    public static bool IsCombo(string id) => id.EndsWith("Combo", StringComparison.Ordinal);

    /// <summary>Wait until the readout of a control contains the expected text.</summary>
    public static void AssertState(WpfLabSession lab, string id, string expected)
    {
        ElementLocator readout = new(AutomationId: id + "State");
        OperationResult reached = new ElementWaiter().Wait(
            lab.ProcessId,
            readout with { NameContains = expected },
            WaitCondition.Exists,
            timeoutMs: StateTimeoutMs,
            windowTitle: Title);
        if (!reached.Success)
        {
            OperationResult state = new ElementStateReader().Read(lab.ProcessId, readout, Title);
            string actual = state.Success ? ((ElementState)state.Data!).Name : state.Error!;
            actual.Should().Contain(expected, $"{id} should reach that state");
        }
    }
}
