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
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>What an expectation may claim, and against which window and element it is read.</summary>
public sealed class VerifiedExpectationTests
{
    private static readonly ElementLocator SaveLocator = new(Name: "Save");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Window_closed_is_refused_for_a_window_the_observation_never_saw(bool dryRun)
    {
        TruthHarness harness = new();
        SceneStore.Entry entry = harness.Observe();

        JsonElement result = await harness.Act(
            new SceneExpectation("window_closed", WindowTitle: "app - main"), entry: entry, dryRun: dryRun);

        TruthHarness.Status(result).Should().Be("blocked", result.ToString());
        result.GetProperty("dispatched").GetBoolean().Should().BeFalse();
        GuardrailScope.Code(result).Should().Be("expect_window_not_observed");
        result.GetProperty("data").GetProperty("windows")[0].GetString().Should().Be(TruthDriver.MainTitle);
        harness.Driver.Acts.Should().Be(0);
        harness.Store.Get(entry.Id).Should().NotBeNull();
    }

    [Fact]
    public async Task A_renamed_window_is_not_closed()
    {
        TruthHarness harness = new();
        harness.Current = [harness.Driver.Window(Environment.ProcessId, TruthDriver.MainHandle, "Renamed")];

        JsonElement result = await harness.Act(new SceneExpectation("window_closed", WindowTitle: TruthDriver.MainTitle));

        TruthHarness.Status(result).Should().Be("dispatched_unconfirmed", result.ToString());
    }

    [Fact]
    public async Task A_window_that_is_gone_is_closed()
    {
        TruthHarness harness = new() { Current = [] };

        JsonElement result = await harness.Act(new SceneExpectation("window_closed", WindowTitle: TruthDriver.MainTitle));

        TruthHarness.Status(result).Should().Be("verified", result.ToString());
    }

    [Fact]
    public async Task Absent_is_refused_in_a_window_the_observation_never_saw()
    {
        TruthHarness harness = new();

        JsonElement result = await harness.Act(
            new SceneExpectation("absent", Locator: SaveLocator, WindowTitle: "Other window"));

        GuardrailScope.Code(result).Should().Be("expect_window_not_observed", result.ToString());
        harness.Driver.Acts.Should().Be(0);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Absent_needs_a_complete_search_without_a_match(bool found, bool cut)
    {
        TruthHarness harness = new();
        // The match is one the page of the scene does not show.
        harness.Driver.Matching = _ => found ? [TruthDriver.Element("e9", "Text", "Gone")] : [];
        SceneStore.Entry entry = harness.Observe();
        harness.Driver.WalkCut = cut;

        JsonElement result = await harness.Act(
            new SceneExpectation("absent", Locator: new ElementLocator(Name: "Gone"), WindowTitle: "app"), entry: entry);

        TruthHarness.Status(result).Should().Be("dispatched_unconfirmed", result.ToString());
    }

    [Theory]
    [InlineData("notes.txt - Editor", "dispatched_unconfirmed")]
    [InlineData(TruthDriver.MainTitle, "verified")]
    public async Task Absent_is_not_proved_in_a_window_that_lost_its_title(string titleAfter, string status)
    {
        TruthHarness harness = new();
        // No window carries the title any more, so the search has nothing to walk.
        harness.Driver.Matching = _ => [];
        SceneStore.Entry entry = harness.Observe();
        harness.Driver.Title = titleAfter;

        JsonElement result = await harness.Act(
            new SceneExpectation("absent", Locator: new ElementLocator(Name: "Unsaved changes"), WindowTitle: "app"),
            entry: entry);

        TruthHarness.Status(result).Should().Be(status, result.ToString());
    }

    [Fact]
    public async Task A_missing_element_keeps_the_diagnosis_of_the_reader()
    {
        TruthHarness harness = new();

        JsonElement result = await harness.Act(new SceneExpectation(
            "exists", Locator: new ElementLocator(AutomationId: "NoteInputs"), WindowTitle: "Nota"));

        TruthHarness.Status(result).Should().Be("dispatched_unconfirmed", result.ToString());
        // The test process has no window, which is what the reader reports.
        result.GetProperty("evidence").GetProperty("error").GetString().Should().Contain("window");
    }

    [Theory]
    [InlineData("value", "typed")]
    [InlineData("name", "Save")]
    [InlineData("value_contains", "yp")]
    [InlineData("toggle", "on")]
    [InlineData("toggle", "TRUE")]
    [InlineData("toggle", "On")]
    public async Task Without_a_locator_the_acted_element_is_read(string kind, string expected)
    {
        TruthHarness harness = new();
        harness.Driver.Pinned = _ => TruthDriver.State(value: "typed", toggle: "On");

        JsonElement result = await harness.Act(new SceneExpectation(kind, expected));

        TruthHarness.Status(result).Should().Be("verified", result.ToString());
        harness.Memory.GetVerifiedSteps(Environment.ProcessId).Should().ContainSingle()
            .Which.Expect.Locator.Should().Be(new ElementLocator(Name: "Save", ControlType: "Button"));
    }

    [Fact]
    public async Task An_acted_element_that_is_gone_verifies_nothing()
    {
        TruthHarness harness = new();

        JsonElement result = await harness.Act(new SceneExpectation("name", "Save"));

        TruthHarness.Status(result).Should().Be("dispatched_unconfirmed", result.ToString());
        result.GetProperty("evidence").GetProperty("code").GetString().Should().Be("target_gone");
    }

    [Fact]
    public async Task A_value_never_verifies_by_a_clipped_prefix()
    {
        const int shown = 512;
        string full = new('a', shown + 100);
        TruthHarness harness = new();
        harness.Driver.Elements[0] = harness.Driver.Elements[0] with { Value = full[..shown], ValueLength = full.Length };
        harness.Driver.Pinned = _ => TruthDriver.State(value: full);

        JsonElement result = await harness.Act(new SceneExpectation("value", full[..shown]));

        TruthHarness.Status(result).Should().Be("dispatched_unconfirmed", result.ToString());
    }

    [Theory]
    [InlineData("exists", null)]
    [InlineData("absent", null)]
    [InlineData("selected_item", "x")]
    public void Some_kinds_still_need_a_locator(string kind, string? expected) =>
        Validate(new SceneExpectation(kind, expected)).Should().Be("Exact AutomationId or Name locator is required.");

    [Fact]
    public void An_empty_locator_stays_refused() =>
        Validate(new SceneExpectation("name", "x", new ElementLocator())).Should().NotBeNull();

    [Theory]
    [InlineData("vision")]
    [InlineData("ocr")]
    public async Task Only_a_uia_target_can_stand_for_the_locator(string source)
    {
        TruthHarness harness = new();
        harness.Driver.Elements[0] = TruthDriver.Element("e1", "Button", "Save", source);

        JsonElement result = await harness.Act(new SceneExpectation("name", "Save"), dryRun: true);

        TruthHarness.Status(result).Should().Be("blocked", result.ToString());
    }

    [Fact]
    public async Task An_unknown_toggle_word_is_refused_before_dispatch()
    {
        TruthHarness harness = new();

        JsonElement result = await harness.Act(new SceneExpectation("toggle", "checked"));

        TruthHarness.Status(result).Should().Be("blocked");
        result.GetProperty("message").GetString().Should().Contain("on, off, true, false or indeterminate");
        harness.Driver.Acts.Should().Be(0);
    }

    [Fact]
    public void An_unknown_kind_names_the_accepted_ones() =>
        Validate(new SceneExpectation("enabled", "true")).Should()
            .StartWith("Unknown expectation kind. Accepted: exists, absent, value, ").And.Contain("visual_change");

    [Fact]
    public async Task An_ambiguous_match_still_exists()
    {
        TruthHarness harness = new();
        harness.Driver.Elements.Add(TruthDriver.Element("e2", "Button", "Save"));

        JsonElement result = await harness.Act(new SceneExpectation("exists", Locator: SaveLocator));

        TruthHarness.Status(result).Should().Be("verified", result.ToString());
        result.GetProperty("evidence").GetProperty("count").GetInt32().Should().Be(2);
    }

    private static string? Validate(SceneExpectation expect) =>
        VerifiedSceneTool.Validate(new SceneAction("o", "e1", "activate", expect));
}
