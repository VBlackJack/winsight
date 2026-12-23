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

using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>observe_scene(format="compact"): the same observation written as rows of cells.</summary>
public sealed class SceneCompactTests
{
    private const string Compact = "compact";
    private const int OutputBudget = 40_000;
    private const int ManyElements = 200;
    private const int CompactSizeCeiling = 15_000;
    private const string HostileName = "line one\nline \"two\"\",\"e15\"],[\"e15";

    private static readonly string[] Columns = ["ref", "role", "name", "value", "id", "actions", "state"];
    private static readonly string[] PointerActions = ["drag_to", "right_click", "double_click"];
    private static readonly WindowBounds WindowArea = new(0, 0, 800, 600);

    private static SceneElement Element(
        string reference, string role, string name, int left = 0, int top = 0,
        IReadOnlyList<string>? actions = null, string? value = null, string? automationId = null) =>
        new(reference, "uia", role, name, value, true, true, false, null, new WindowBounds(left, top, 100, 20),
            actions ?? ["activate", "focus", "key_chord", .. PointerActions],
            new WindowIdentity(Environment.ProcessId, TruthDriver.MainHandle, WindowArea),
            new ElementLocator(AutomationId: automationId, Name: name, ControlType: role), "id-" + reference);

    private static TruthHarness Harness(params SceneElement[] elements)
    {
        TruthHarness harness = new();
        harness.Driver.Elements.Clear();
        harness.Driver.Elements.AddRange(elements);
        return harness;
    }

    private static SceneElement[] Buttons(int count, int nameLength = 0) =>
        Enumerable.Range(1, count)
            .Select(i => Element("e" + i, "Button", ("Button " + i).PadRight(nameLength, 'x'), top: i))
            .ToArray();

    private static string Observe(TruthHarness harness, string? format = null, int? maxResults = null) =>
        format is null
            ? VerifiedSceneTool.Observe(harness.Store, new SessionTarget(), Environment.ProcessId, maxResults: maxResults)
            : VerifiedSceneTool.Observe(harness.Store, new SessionTarget(), Environment.ProcessId, maxResults: maxResults, format: format);

    private static JsonElement Data(string response) => GuardrailScope.Parse(response).GetProperty("data");

    private static List<string[]> Rows(JsonElement observation) =>
        observation.GetProperty("capture").GetProperty("windows")[0].GetProperty("rows").EnumerateArray()
            .Select(row => row.EnumerateArray().Select(cell => cell.GetString()!).ToArray())
            .ToList();

    [Fact]
    public void Json_stays_byte_identical_by_default_and_when_asked_for()
    {
        TruthHarness harness = Harness(Buttons(3));

        foreach (string? format in new[] { null, "json" })
        {
            string response = Observe(harness, format);
            SceneStore.Entry entry = harness.Store.Latest()!;

            response.Should().Be(ExpectedJson(entry));
        }
    }

    private static string ExpectedJson(SceneStore.Entry entry)
    {
        const string Head =
            """{"success":true,"data":{"id":"$id","processId":$pid,"processStart":$start,"expires":$expires,"capture":{"windows":[{"processId":$pid,"windowHandle":42,"title":"App - Main","processName":"app","isForeground":true,"x":0,"y":0,"width":800,"height":600,"kind":"main","className":"","ownerHandle":0,"isModal":false}],"elements":[""";
        const string Item =
            """{"ref":"e$i","source":"uia","role":"Button","name":"Button $i","enabled":true,"visible":true,"focused":false,"bounds":{"left":0,"top":$i,"width":100,"height":20},"actions":["activate","focus","key_chord","drag_to","right_click","double_click"],"locator":{"name":"Button $i","controlType":"Button","isEmpty":false},"windowHandle":42}""";
        const string Tail = """],"truncated":false,"source":"uia"}}}""";

        string head = Head
            .Replace("$id", entry.Id)
            .Replace("$pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture))
            .Replace("$start", entry.ProcessStart.ToString(CultureInfo.InvariantCulture))
            .Replace("$expires", JsonSerializer.Serialize(entry.Expires));
        IEnumerable<string> items = Enumerable.Range(1, 3)
            .Select(i => Item.Replace("$i", i.ToString(CultureInfo.InvariantCulture)));
        return head + string.Join(",", items) + Tail;
    }

    [Fact]
    public void Compact_writes_rows_under_each_window_and_states_the_columns_once()
    {
        TruthHarness harness = Harness(Element("e1", "Edit", "Name", value: "Ada", automationId: "nameBox", actions: ["set_value", .. PointerActions]));

        JsonElement data = Data(Observe(harness, Compact));

        JsonElement capture = data.GetProperty("capture");
        capture.TryGetProperty("elements", out _).Should().BeFalse();
        capture.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).Should().Equal(Columns);
        capture.GetProperty("note").GetString().Should().Contain("drag_to").And.Contain("right_click").And.Contain("double_click");
        capture.GetProperty("omittedElements").GetInt32().Should().Be(0);
        data.GetProperty("id").GetString().Should().Be(harness.Store.Latest()!.Id);
        data.TryGetProperty("expires", out _).Should().BeTrue();
        JsonElement window = capture.GetProperty("windows")[0];
        window.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "windowHandle", "title", "kind", "isModal", "isForeground", "x", "y", "width", "height", "rows");
        // Trailing empty cells are dropped: no state here.
        Rows(data).Single().Should().Equal("e1", "Edit", "Name", "Ada", "nameBox", "set_value");
    }

    [Fact]
    public void The_state_cell_holds_only_what_differs_from_normal()
    {
        SceneElement busy = Element("e1", "CheckBox", "All", actions: PointerActions) with
        {
            Enabled = false,
            Visible = false,
            Selected = true,
            Focused = true,
            ToggleState = "On",
            ExpandCollapseState = "Expanded",
            NameLength = 600,
            ValueLength = 900,
        };
        SceneElement calm = Element("e2", "CheckBox", "None", top: 30, actions: PointerActions) with
        {
            Selected = false,
            ToggleState = "Off",
            ExpandCollapseState = "Collapsed",
        };

        List<string[]> rows = Rows(Data(Observe(Harness(busy, calm), Compact)));

        rows[0].Should().Equal("e1", "CheckBox", "All", "", "", "",
            "disabled,offscreen,selected,focused,toggle:On,expanded,name:600,value:900");
        rows[1].Should().Equal("e2", "CheckBox", "None");
    }

    [Fact]
    public void Elements_with_nothing_to_say_are_counted_and_stay_in_the_observation()
    {
        TruthHarness harness = Harness(
            Element("e1", "Pane", "", actions: PointerActions),
            Element("e2", "Pane", "", actions: ["scroll", .. PointerActions]),
            Element("e3", "Text", "Ready", actions: PointerActions));

        JsonElement data = Data(Observe(harness, Compact));

        Rows(data).Select(r => r[0]).Should().Equal("e2", "e3");
        data.GetProperty("capture").GetProperty("omittedElements").GetInt32().Should().Be(1);
        harness.Store.Latest()!.Capture.Elements.Select(e => e.Ref).Should().Equal("e1", "e2", "e3");
    }

    [Fact]
    public void Rows_read_from_top_to_bottom_then_left_to_right()
    {
        TruthHarness harness = Harness(
            Element("e1", "Text", "fourth", left: 200, top: 50),
            Element("e2", "Text", "second", left: 300, top: 10),
            Element("e3", "Text", "third", left: 0, top: 50),
            Element("e4", "Text", "first", left: 20, top: 10));

        Rows(Data(Observe(harness, Compact))).Select(r => r[2]).Should().Equal("first", "second", "third", "fourth");
    }

    [Fact]
    public void Screen_text_cannot_create_a_row_or_a_cell()
    {
        TruthHarness harness = Harness(Element("e1", "Text", HostileName, actions: PointerActions));

        List<string[]> rows = Rows(Data(Observe(harness, Compact)));

        rows.Should().ContainSingle().Which.Should().Equal("e1", "Text", HostileName);
    }

    [Fact]
    public void Compact_reads_a_thousand_elements_by_default_and_json_two_hundred()
    {
        TruthHarness harness = Harness(Buttons(1100));

        Observe(harness);
        harness.Store.Latest()!.Capture.Elements.Should().HaveCount(200);

        Observe(harness, Compact);
        harness.Store.Latest()!.Capture.Elements.Should().HaveCount(1000);

        Observe(harness, Compact, maxResults: 50);
        harness.Store.Latest()!.Capture.Elements.Should().HaveCount(50);
    }

    [Fact]
    public void Two_hundred_elements_are_small_in_compact()
    {
        SceneElement[] elements = Enumerable.Range(1, ManyElements)
            .Select(i => i % 2 == 0
                ? Element("e" + i, "Button", "Open item " + i, top: i, automationId: "openButton" + i)
                : Element("e" + i, "Text", "Status line number " + i, top: i, actions: PointerActions))
            .ToArray();
        TruthHarness harness = Harness(elements);

        string json = Observe(harness);
        string compact = Observe(harness, Compact);

        TestContext.Current.TestOutputHelper!.WriteLine(
            $"json={json.Length} compact={compact.Length} ratio={(double)json.Length / compact.Length:F1}");
        Rows(Data(compact)).Should().HaveCount(ManyElements);
        compact.Length.Should().BeLessThan(CompactSizeCeiling);
    }

    [Fact]
    public void The_output_budget_stops_the_rows_and_says_how_to_narrow()
    {
        TruthHarness harness = Harness(Buttons(1000, nameLength: 100));

        string response = Observe(harness, Compact);

        response.Length.Should().BeLessThanOrEqualTo(OutputBudget).And.BeGreaterThan(OutputBudget - 500);
        JsonElement data = Data(response);
        JsonElement capture = data.GetProperty("capture");
        capture.GetProperty("truncated").GetBoolean().Should().BeTrue();
        capture.GetProperty("truncationReason").GetString().Should().Be("output_budget");
        capture.GetProperty("narrowWith").GetString().Should().Contain("windowTitle").And.Contain("filterText");
        List<string[]> rows = Rows(data);
        rows.Count.Should().BeInRange(1, 999);
        rows[0][0].Should().Be("e1");
        harness.Store.Latest()!.Capture.Elements.Should().HaveCount(1000);
    }

    [Fact]
    public void A_scene_within_the_budget_is_not_truncated()
    {
        JsonElement capture = Data(Observe(Harness(Buttons(3)), Compact)).GetProperty("capture");

        capture.GetProperty("truncated").GetBoolean().Should().BeFalse();
        capture.TryGetProperty("truncationReason", out _).Should().BeFalse();
        capture.TryGetProperty("narrowWith", out _).Should().BeFalse();
    }

    [Fact]
    public async Task A_ref_read_in_compact_acts_and_observe_after_stays_compact()
    {
        TruthHarness harness = Harness(Buttons(3));
        JsonElement data = Data(Observe(harness, Compact));
        string reference = Rows(data).Single(r => r[2] == "Button 2")[0];

        JsonElement result = await Act(harness, data, reference, observeAfter: true);

        TruthHarness.Status(result).Should().Be("verified");
        harness.Driver.Actions.Should().ContainSingle().Which.Target.Should().Be(reference);
        Rows(result.GetProperty("nextObservation")).Should().HaveCount(3);
    }

    [Fact]
    public async Task A_recovery_observation_keeps_the_compact_format()
    {
        TruthHarness harness = Harness(Buttons(3));
        harness.Driver.OnAct = _ => OperationResult.Failure("stale: target changed.");
        JsonElement data = Data(Observe(harness, Compact));

        JsonElement result = await Act(harness, data, "e2");

        TruthHarness.Status(result).Should().Be("stale");
        JsonElement recovery = result.GetProperty("recovery");
        Rows(recovery).Should().HaveCount(3);
        harness.Store.Get(recovery.GetProperty("id").GetString()!)!.EffectiveFilter.Compact.Should().BeTrue();
    }

    [Fact]
    public void An_unknown_format_is_refused_with_the_accepted_values()
    {
        TruthHarness harness = Harness(Buttons(1));

        JsonElement result = GuardrailScope.Parse(Observe(harness, "yaml"));

        result.GetProperty("success").GetBoolean().Should().BeFalse();
        result.GetProperty("error").GetString().Should().Contain("json").And.Contain(Compact);
        harness.Store.Latest().Should().BeNull();
    }

    [Fact]
    public void The_instructions_say_how_to_read_a_whole_window()
    {
        McpServerConfiguration.Instructions.Should().Contain("observe_scene(format=\"compact\")");
    }

    private static async Task<JsonElement> Act(TruthHarness harness, JsonElement observation, string reference, bool observeAfter = false)
    {
        SceneAction request = new(observation.GetProperty("id").GetString()!, reference, "activate",
            new SceneExpectation("exists", Locator: new ElementLocator(Name: "Button 2", ControlType: "Button")),
            TimeoutMs: 100, ObserveAfter: observeAfter);
        return GuardrailScope.Parse(await VerifiedSceneTool.Execute(harness.Store, request, TestContext.Current.CancellationToken));
    }
}
