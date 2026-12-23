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

/// <summary>Located observations, closed windows and title filters compare what was really walked.</summary>
public sealed class ReviewedComparisonTests
{
    private const string Verified = "verified";
    private const string Unconfirmed = "dispatched_unconfirmed";
    private const int PageSize = 200;
    private static readonly SceneExpectation AnyChange = new("any_change");

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task An_unchanged_scene_is_no_change_for_a_located_observation(int windows)
    {
        WindowedHarness harness = new();
        harness.Driver.Add(2);
        if (windows > 1)
        {
            harness.Driver.Windows.Add((WindowedDriver.OtherHandle, WindowedDriver.OtherTitle));
            harness.Driver.Add(2, window: WindowedDriver.OtherHandle);
        }

        JsonElement result = await harness.Act(AnyChange, Locate(harness));

        TruthHarness.Status(result).Should().Be(Unconfirmed, result.ToString());
    }

    [Fact]
    public async Task A_change_after_a_located_observation_still_verifies()
    {
        WindowedHarness harness = new();
        harness.Driver.Add(2);
        harness.Driver.OnAct = () => harness.Driver.Add(1);

        JsonElement result = await harness.Act(AnyChange, Locate(harness));

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
    }

    [Fact]
    public async Task The_observe_after_diff_of_a_located_observation_removes_nothing()
    {
        WindowedHarness harness = new();
        harness.Driver.Add(2);

        JsonElement result = await harness.Act(
            new SceneExpectation("window_open", WindowTitle: WindowedDriver.MainTitle), Locate(harness), observeAfter: true);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
        result.GetProperty("diff").GetProperty("elementsRemoved").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_target_that_left_with_its_window_is_not_unrelated()
    {
        WindowedHarness harness = new();
        harness.Driver.Windows.Insert(0, (WindowedDriver.OtherHandle, WindowedDriver.OtherTitle));
        harness.Driver.Add(1, window: WindowedDriver.OtherHandle);
        harness.Driver.Add(PageSize);
        harness.Driver.OnAct = () => harness.Driver.Windows.RemoveAt(0);

        JsonElement result = await harness.Act(AnyChange);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
        result.TryGetProperty("hint", out _).Should().BeFalse(result.ToString());
    }

    [Fact]
    public async Task The_order_of_windows_the_filter_leaves_out_does_not_matter()
    {
        WindowedHarness harness = new();
        harness.Driver.Windows.Add((WindowedDriver.OtherHandle, WindowedDriver.OtherTitle));
        harness.Driver.Add(PageSize + 1);
        SceneStore.Entry entry = harness.Observe(title: "Main");
        harness.Driver.OnAct = () =>
        {
            harness.Driver.Windows.Reverse();
            harness.Driver.Elements.Insert(1, WindowedDriver.Element("new", "Pane", "Panel"));
        };

        JsonElement result = await harness.Act(AnyChange, entry);

        TruthHarness.Status(result).Should().Be(Verified, result.ToString());
    }

    // What locate_scene_target stores: the observation plus v1, filtered on the located window.
    private static SceneStore.Entry Locate(WindowedHarness harness)
    {
        SceneStore.Entry source = harness.Observe();
        SceneElement vision = WindowedDriver.Element("v1", "visual_target", "save") with { Source = "vision" };
        SceneVisionTool.Located(harness.Store, source, harness.Driver.Descriptors(Environment.ProcessId)[0],
            source.Capture with { Elements = [.. source.Capture.Elements, vision], Source = "uia+vision" });
        return harness.Store.Latest()!;
    }
}
