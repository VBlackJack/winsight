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

using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>any_change compares what both captures could see, in the same scope.</summary>
public sealed class AnyChangeComparisonTests
{
    private const string Verified = "verified";
    private const string Unconfirmed = "dispatched_unconfirmed";
    private const int PageSize = 200;
    private static readonly SceneExpectation AnyChange = new("any_change");

    [Fact]
    public async Task A_window_title_no_observed_window_has_is_refused()
    {
        WindowedHarness harness = TwoWindows();

        JsonElement result = await harness.Act(AnyChange with { WindowTitle = "Missing" });

        GuardrailScope.Code(result).Should().Be("expect_window_not_observed", result.ToString());
        harness.Driver.Acts.Should().Be(0);
    }

    [Fact]
    public async Task A_window_title_left_out_by_the_observation_filter_is_refused()
    {
        WindowedHarness harness = TwoWindows();
        SceneStore.Entry entry = harness.Observe(title: "Main");

        JsonElement result = await harness.Act(AnyChange with { WindowTitle = "settings" }, entry);

        GuardrailScope.Code(result).Should().Be("expect_window_not_observed", result.ToString());
        harness.Driver.Acts.Should().Be(0);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("settings")]
    public async Task A_window_title_scopes_both_sides_alike(string title)
    {
        WindowedHarness harness = TwoWindows();

        JsonElement result = await harness.Act(AnyChange with { WindowTitle = title });

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Fact]
    public async Task An_element_filter_that_empties_the_scope_does_not_refuse()
    {
        WindowedHarness harness = TwoWindows();
        SceneStore.Entry entry = harness.Observe(filterText: "Button 1");

        JsonElement result = await harness.Act(AnyChange with { WindowTitle = "settings" }, entry);

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Fact]
    public async Task A_window_opened_outside_the_scope_still_counts()
    {
        WindowedHarness harness = TwoWindows();
        harness.Driver.OnAct = () => harness.Driver.Windows.Add((99, "Popup"));

        JsonElement result = await harness.Act(AnyChange with { WindowTitle = "main" });

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
    }

    [Theory]
    [InlineData(TraversalTruncationReasons.TimeBudget)]
    [InlineData(TraversalTruncationReasons.NodeLimit)]
    [InlineData(TraversalTruncationReasons.ComError)]
    public async Task What_an_incomplete_second_walk_missed_is_not_removed(string reason)
    {
        WindowedHarness harness = Buttons(5);
        harness.Driver.OnAct = () =>
        {
            harness.Driver.Elements.RemoveRange(2, 3);
            harness.Driver.WalkReason = () => reason;
        };

        JsonElement result = await harness.Act(AnyChange);

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Theory]
    [InlineData(TraversalTruncationReasons.TimeBudget)]
    [InlineData(TraversalTruncationReasons.ComError)]
    public async Task What_an_incomplete_baseline_missed_is_not_added(string reason)
    {
        WindowedHarness harness = Buttons(2);
        harness.Driver.WalkReason = () => reason;
        SceneStore.Entry entry = harness.Observe();
        harness.Driver.WalkReason = () => null;
        harness.Driver.Add(3);

        JsonElement result = await harness.Act(AnyChange, entry);

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Fact]
    public async Task Two_walks_that_only_failed_reads_compare_as_before()
    {
        WindowedHarness harness = Buttons(2);
        harness.Driver.WalkReason = () => TraversalTruncationReasons.ComError;
        harness.Driver.OnAct = () => harness.Driver.Add(1);

        JsonElement result = await harness.Act(AnyChange);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
    }

    [Fact]
    public async Task An_unidentified_element_of_an_incomplete_walk_is_not_added()
    {
        WindowedHarness harness = Buttons(2);
        harness.Driver.OnAct = () =>
        {
            harness.Driver.Elements.Add(WindowedDriver.Element("e9", "Button", "Ghost") with { Identity = string.Empty });
            harness.Driver.WalkReason = () => TraversalTruncationReasons.ComError;
        };

        JsonElement result = await harness.Act(AnyChange);

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Fact]
    public async Task Pages_of_reordered_windows_are_not_compared_element_by_element()
    {
        WindowedHarness harness = new();
        harness.Driver.Windows.Add((WindowedDriver.OtherHandle, WindowedDriver.OtherTitle));
        harness.Driver.Add(PageSize);
        harness.Driver.Add(PageSize, window: WindowedDriver.OtherHandle);
        harness.Driver.OnAct = () => harness.Driver.Windows.Reverse();

        JsonElement result = await harness.Act(AnyChange);

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Fact]
    public async Task The_observe_after_diff_follows_the_same_rules()
    {
        WindowedHarness harness = Buttons(5);
        harness.Driver.OnAct = () =>
        {
            harness.Driver.Elements.RemoveRange(2, 3);
            harness.Driver.WalkReason = () => TraversalTruncationReasons.TimeBudget;
        };

        JsonElement result = await harness.Act(
            new SceneExpectation("window_open", WindowTitle: WindowedDriver.MainTitle), observeAfter: true);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
        result.GetProperty("diff").GetProperty("elementsRemoved").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_unrelated_hint_ignores_what_an_incomplete_walk_missed()
    {
        WindowedHarness harness = Buttons(2);
        harness.Driver.OnAct = () =>
        {
            harness.Driver.Elements[1] = harness.Driver.Elements[1] with { Name = "Changed" };
            harness.Driver.Elements.RemoveAt(0);
            harness.Driver.WalkReason = () => TraversalTruncationReasons.TimeBudget;
        };

        JsonElement result = await harness.Act(AnyChange);

        result.GetProperty("hint").GetProperty("code").GetString().Should().Be("any_change_unrelated", result.ToString());
    }

    [Fact]
    public async Task Menu_elements_past_the_first_page_are_not_a_popup()
    {
        WindowedHarness harness = Menu();

        JsonElement result = await harness.Act(AnyChange);

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Fact]
    public async Task A_menu_element_opened_past_the_first_page_is_a_popup()
    {
        WindowedHarness harness = Menu();
        harness.Driver.OnAct = () => harness.Driver.Add(1, "MenuItem");

        JsonElement result = await harness.Act(AnyChange);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
    }

    [Fact]
    public async Task An_incomplete_menu_baseline_proves_no_popup()
    {
        WindowedHarness harness = Menu();
        harness.Driver.WalkReason = () => TraversalTruncationReasons.TimeBudget;
        harness.Driver.OnAct = () => harness.Driver.Add(1, "MenuItem");

        JsonElement result = await harness.Act(AnyChange);

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    private static WindowedHarness Buttons(int count)
    {
        WindowedHarness harness = new();
        harness.Driver.Add(count);
        return harness;
    }

    private static WindowedHarness TwoWindows()
    {
        WindowedHarness harness = Buttons(2);
        harness.Driver.Windows.Add((WindowedDriver.OtherHandle, WindowedDriver.OtherTitle));
        harness.Driver.Add(2, window: WindowedDriver.OtherHandle);
        return harness;
    }

    // A menu bar item first, more menu items past the first page.
    private static WindowedHarness Menu()
    {
        WindowedHarness harness = new();
        harness.Driver.Add(1, "MenuItem");
        harness.Driver.Add(PageSize);
        harness.Driver.Add(2, "MenuItem");
        return harness;
    }
}
