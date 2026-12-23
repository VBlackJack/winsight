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

using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Serialization;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>Where compact rows go: per window, in reading order, and into locate_scene_target replies.</summary>
public sealed class SceneCompactLayoutTests
{
    private const long MainHandle = 42;
    private const long DialogHandle = 43;
    private const long GoneHandle = 44;
    private const int OutputBudget = 40_000;

    private static readonly WindowBounds WindowArea = new(0, 0, 800, 600);
    private static readonly string[] PointerActions = ["drag_to", "right_click", "double_click"];

    private static SceneElement Element(
        string reference, string name, long window = MainHandle, int top = 0, string source = "uia",
        IReadOnlyList<string>? actions = null, WindowBounds? bounds = null, double? confidence = null) =>
        new(reference, source, "Text", name, null, true, true, false, null, bounds ?? new WindowBounds(0, top, 100, 20),
            actions ?? PointerActions, new WindowIdentity(Environment.ProcessId, window, WindowArea),
            new ElementLocator(), "id-" + reference, Confidence: confidence);

    private static WindowDescriptor Descriptor(long handle) =>
        new(Environment.ProcessId, handle, "Window " + handle, "app", true, 0, 0, 800, 600, "main", "", 0, false);

    private static SceneStore.Entry Add(SceneStore store, bool compact, params SceneElement[] elements) =>
        store.Add(Environment.ProcessId, 1, null,
            new SceneCapture([Descriptor(MainHandle), Descriptor(DialogHandle)], elements, false, "uia"),
            filter: new SceneCaptureFilter(MaxResults: 1000, Compact: compact));

    private static JsonElement Windows(JsonElement observation) => observation.GetProperty("capture").GetProperty("windows");

    private static List<string[]> Rows(JsonElement window) =>
        window.GetProperty("rows").EnumerateArray()
            .Select(row => row.EnumerateArray().Select(cell => cell.GetString()!).ToArray())
            .ToList();

    private static JsonElement Shape(SceneStore.Entry entry) =>
        JsonSerializer.SerializeToElement(SceneCompactWriter.Shape(entry), JsonOptions.Default);

    private static string Locate(SceneStore store, SceneStore.Entry source, SceneElement node) =>
        SceneVisionTool.Located(store, source, Descriptor(MainHandle),
            source.Capture with { Elements = [.. source.Capture.Elements, node], Source = "uia+vision" });

    private static SceneElement Vision(int top) =>
        Element("v1", "save button", top: top, source: "vision", confidence: 0.93,
            actions: ["activate", "right_click", "double_click"]);

    [Fact]
    public void Rows_go_under_their_own_window_and_ocr_rows_keep_their_actions()
    {
        SceneStore store = new TruthHarness().Store;
        SceneStore.Entry entry = Add(store, compact: true,
            Element("e1", "in main"),
            Element("e2", "in dialog", DialogHandle),
            Element("e3", "window gone", GoneHandle),
            Element("t4", "recognized", source: "ocr", top: 30, actions: ["activate", "right_click", "double_click"]));

        JsonElement windows = Windows(Shape(entry));

        windows.EnumerateArray().Select(w => w.GetProperty("windowHandle").GetInt64())
            .Should().Equal(MainHandle, DialogHandle, GoneHandle);
        Rows(windows[0]).Select(r => r[0]).Should().Equal("e1", "t4");
        Rows(windows[1]).Select(r => r[0]).Should().Equal("e2");
        Rows(windows[2]).Select(r => r[0]).Should().Equal("e3");
        Rows(windows[0])[1][5].Should().Be("activate,right_click,double_click");
    }

    [Fact]
    public void Elements_without_bounds_come_after_the_positioned_ones()
    {
        SceneStore store = new TruthHarness().Store;
        SceneStore.Entry entry = Add(store, compact: true,
            Element("e1", "nowhere", bounds: new WindowBounds(0, 0, 0, 0)),
            Element("e2", "title", top: 50));

        Rows(Windows(Shape(entry))[0]).Select(r => r[0]).Should().Equal("e2", "e1");
    }

    [Fact]
    public void A_located_target_keeps_the_compact_format_and_says_its_confidence()
    {
        SceneStore store = new TruthHarness().Store;
        SceneStore.Entry source = Add(store, compact: true, Element("e1", "title"));

        JsonElement data = GuardrailScope.Parse(Locate(store, source, Vision(top: 30))).GetProperty("data");

        data.GetProperty("capture").GetProperty("note").GetString().Should().Contain("OCR and vision targets");
        Rows(Windows(data)[0])[1].Should().Equal("v1", "Text", "save button", "", "", "activate,right_click,double_click", "confidence:0.93");
        SceneCaptureFilter filter = store.Get(data.GetProperty("id").GetString()!)!.EffectiveFilter;
        filter.Compact.Should().BeTrue();
        filter.MaxResults.Should().Be(1000);
    }

    [Fact]
    public void A_located_target_is_never_cut_by_the_output_budget()
    {
        SceneStore store = new TruthHarness().Store;
        SceneStore.Entry source = Add(store, compact: true,
            Enumerable.Range(1, 900).Select(i => Element("e" + i, new string('x', 100), top: i)).ToArray());

        string response = Locate(store, source, Vision(top: 5000));

        response.Length.Should().BeLessThanOrEqualTo(OutputBudget);
        JsonElement data = GuardrailScope.Parse(response).GetProperty("data");
        data.GetProperty("capture").GetProperty("truncationReason").GetString().Should().Be("output_budget");
        List<string[]> rows = Rows(Windows(data)[0]);
        rows[0][0].Should().Be("e1");
        rows[^1][0].Should().Be("v1");
    }

    [Fact]
    public void A_target_located_from_a_json_observation_stays_json()
    {
        SceneStore store = new TruthHarness().Store;
        SceneStore.Entry source = Add(store, compact: false, Element("e1", "title"));

        JsonElement data = GuardrailScope.Parse(Locate(store, source, Vision(top: 30))).GetProperty("data");

        data.GetProperty("capture").GetProperty("elements").GetArrayLength().Should().Be(2);
        store.Get(data.GetProperty("id").GetString()!)!.EffectiveFilter.MaxResults.Should().Be(200);
    }

    [Fact]
    public void The_description_states_both_element_defaults()
    {
        string description = typeof(VerifiedSceneTool).GetMethod(nameof(VerifiedSceneTool.Observe))!
            .GetCustomAttribute<DescriptionAttribute>()!.Description;

        description.Should().Contain("up to 1000 elements by default (200 in json)");
    }
}
