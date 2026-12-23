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

/// <summary>
/// An observation made by locate_scene_target compares what its source observation
/// could see, through the filters of that source.
/// </summary>
public sealed class LocatedComparisonTests
{
    private const string Verified = "verified";
    private const string Unconfirmed = "dispatched_unconfirmed";
    private const int Buttons = 300;
    private const int PastTheDefaultPage = 250;
    private const int FullPage = 1000;
    private const int DefaultPage = 200;
    private const int InterleavedElements = 500;
    private const int ButtonSpacing = 5;
    private const int LateButton = 450;
    private static readonly SceneExpectation AnyChange = new("any_change");

    [Fact]
    public async Task A_change_past_the_default_page_of_a_json_source_is_seen()
    {
        WindowedHarness harness = Scene(Buttons);
        harness.Driver.OnAct = () => Rename(harness, PastTheDefaultPage);

        JsonElement result = await Act(harness, Locate(harness, Capture(harness)), "e" + PastTheDefaultPage);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
    }

    [Fact]
    public async Task A_change_of_a_target_a_text_filter_reached_is_seen()
    {
        WindowedHarness harness = Scene(Buttons);
        SceneStore.Entry source = Capture(harness, filterText: "Button " + PastTheDefaultPage);
        harness.Driver.OnAct = () => harness.Driver.Elements[PastTheDefaultPage - 1] =
            harness.Driver.Elements[PastTheDefaultPage - 1] with { Value = "on" };

        JsonElement result = await Act(harness, Locate(harness, source), "e" + PastTheDefaultPage);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
    }

    [Fact]
    public async Task An_unchanged_scene_of_an_actionable_only_source_is_no_change()
    {
        WindowedHarness harness = WithPassiveElement();

        JsonElement result = await Act(harness, Locate(harness, Capture(harness, actionableOnly: true)), "e1");

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Fact]
    public async Task The_observe_after_diff_of_an_actionable_only_source_removes_nothing()
    {
        WindowedHarness harness = WithPassiveElement();

        JsonElement result = await Act(
            harness, Locate(harness, Capture(harness, actionableOnly: true)), "e1",
            new SceneExpectation("window_open", WindowTitle: WindowedDriver.MainTitle), observeAfter: true);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
        result.GetProperty("diff").GetProperty("elementsRemoved").GetArrayLength().Should().Be(0, result.ToString());
    }

    [Fact]
    public async Task An_unchanged_scene_of_a_title_filtered_source_is_no_change()
    {
        WindowedHarness harness = Scene(2);
        harness.Driver.Windows.Add((WindowedDriver.OtherHandle, WindowedDriver.OtherTitle));
        harness.Driver.Add(2, window: WindowedDriver.OtherHandle);

        JsonElement result = await Act(harness, Locate(harness, Capture(harness, title: "Main")), "e1");

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Fact]
    public async Task A_change_away_from_the_target_carries_the_unrelated_hint()
    {
        WindowedHarness harness = Scene(2);
        harness.Driver.OnAct = () => Rename(harness, 2);

        JsonElement result = await Act(harness, Locate(harness, Capture(harness)), "e1");

        result.GetProperty("hint").GetProperty("code").GetString().Should().Be("any_change_unrelated", result.ToString());
    }

    [Fact]
    public async Task The_observe_after_diff_of_a_cut_actionable_only_source_is_empty()
    {
        WindowedHarness harness = Interleaved();

        JsonElement result = await Act(
            harness, Locate(harness, Capture(harness, actionableOnly: true, maximum: DefaultPage)), "e" + ButtonSpacing,
            new SceneExpectation("window_open", WindowTitle: WindowedDriver.MainTitle), observeAfter: true);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
        result.GetProperty("diff").GetProperty("elementsAdded").GetArrayLength().Should().Be(0, result.ToString());
        result.GetProperty("diff").GetProperty("elementsRemoved").GetArrayLength().Should().Be(0, result.ToString());
    }

    [Fact]
    public async Task A_change_past_the_default_page_of_an_actionable_only_source_is_seen()
    {
        WindowedHarness harness = Interleaved();
        SceneStore.Entry source = Capture(harness, actionableOnly: true);
        harness.Driver.OnAct = () => Rename(harness, LateButton);

        JsonElement result = await Act(harness, Locate(harness, source), "e" + LateButton);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
    }

    // Each button follows four passive texts, which have pointer actions only.
    private static WindowedHarness Interleaved()
    {
        WindowedHarness harness = new();
        for (int i = 1; i <= InterleavedElements; i++)
        {
            harness.Driver.Elements.Add(i % ButtonSpacing == 0
                ? WindowedDriver.Element("e" + i, "Button", "Button " + i)
                : WindowedDriver.Element("e" + i, "Text", "Text " + i) with { Actions = ["right_click"] });
        }
        return harness;
    }

    private static WindowedHarness Scene(int count)
    {
        WindowedHarness harness = new();
        harness.Driver.Add(count);
        return harness;
    }

    // Kept by the loose baseline, left out of the strict observation: it has pointer actions only.
    private static WindowedHarness WithPassiveElement()
    {
        WindowedHarness harness = Scene(2);
        harness.Driver.Elements.Add(
            WindowedDriver.Element("e3", "Text", "Status") with { Actions = ["right_click"] });
        return harness;
    }

    private static void Rename(WindowedHarness harness, int number) =>
        harness.Driver.Elements[number - 1] = harness.Driver.Elements[number - 1] with { Name = "Renamed" };

    private static SceneStore.Entry Capture(
        WindowedHarness harness, string? title = null, bool actionableOnly = false, string? filterText = null,
        int maximum = FullPage) =>
        VerifiedSceneTool.Capture(
            harness.Store, Environment.ProcessId, title, maximum, actionableOnly, filterText);

    private static SceneStore.Entry Locate(WindowedHarness harness, SceneStore.Entry source)
    {
        SceneElement vision = WindowedDriver.Element("v1", "visual_target", "save") with { Source = "vision" };
        SceneVisionTool.Located(harness.Store, source, harness.Driver.Descriptors(Environment.ProcessId)[0],
            source.Capture with { Elements = [.. source.Capture.Elements, vision], Source = "uia+vision" });
        return harness.Store.Latest()!;
    }

    // A vision target is dispatched from a real screenshot, so an eN reference of the
    // located observation is acted on; the vision element stays in that observation.
    private static async Task<JsonElement> Act(
        WindowedHarness harness, SceneStore.Entry entry, string target,
        SceneExpectation? expect = null, bool observeAfter = false)
    {
        SceneAction request = new(
            entry.Id, target, "activate", expect ?? AnyChange, TimeoutMs: 1, ObserveAfter: observeAfter);
        return GuardrailScope.Parse(await VerifiedSceneTool.Execute(harness.Store, request, TestContext.Current.CancellationToken));
    }
}
