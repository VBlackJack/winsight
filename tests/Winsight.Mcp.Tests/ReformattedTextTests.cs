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

/// <summary>A field that reformats what was typed does not let the text into a saved profile.</summary>
public sealed class ReformattedTextTests
{
    private const string ContainsTypedText = "expected_contains_typed_text";

    private readonly TruthHarness _harness = new();

    [Theory]
    [InlineData("value", "4111111111111111", "4111 1111 1111 1111")]
    [InlineData("value", "jane@corp.example", "JANE@CORP.EXAMPLE")]
    [InlineData("value_contains", "line one\nline two", "line one\r\nline two")]
    [InlineData("value", "12", "1,2")]
    public async Task A_set_value_step_reading_its_own_element_is_left_out(string kind, string typed, string shown)
    {
        await SetValue(typed, new SceneExpectation(kind, shown), shown);

        Skipped().Should().ContainSingle().Which.Should().Be(ContainsTypedText);
        Recorded().Should().BeEmpty();
    }

    [Fact]
    public void The_same_locator_written_out_reads_the_acted_element_too()
    {
        Record(new SceneExpectation("value", "41 11", new ElementLocator(Name: "Save")), "4111");

        Skipped().Should().ContainSingle().Which.Should().Be(ContainsTypedText);
    }

    [Theory]
    [InlineData("4111111111111111", "Card 4111-1111-1111-1111 added")]
    [InlineData("jane@corp.example", "Signed in as JANE@CORP.EXAMPLE")]
    [InlineData("4111111111111111", "4111 1111")]
    public async Task A_later_step_quoting_the_text_in_another_form_is_left_out(string typed, string expected)
    {
        await SetValue(typed, new SceneExpectation("value", "other"), "other");
        _harness.Driver.Pinned = _ => TruthDriver.State(name: expected);

        await _harness.Act(new SceneExpectation("name", expected));

        Skipped().Should().Contain(ContainsTypedText);
        Recorded().Should().NotContain(step => step.Expect.Kind == "name");
    }

    [Theory]
    [InlineData("----", "Done")]
    [InlineData("a b", "AB")]
    public async Task A_typed_text_with_too_few_letters_or_digits_hides_nothing(string typed, string expected)
    {
        await SetValue(typed, new SceneExpectation("value", "other"), "other");
        _harness.Driver.Pinned = _ => TruthDriver.State(name: expected);

        await _harness.Act(new SceneExpectation("name", expected));

        Recorded().Should().Contain(step => step.Expect.Kind == "name");
    }

    [Fact]
    public async Task A_short_label_found_inside_a_long_typed_sentence_is_kept()
    {
        await SetValue("Please open the file and save it", new SceneExpectation("value", "other"), "other");
        _harness.Driver.Pinned = _ => TruthDriver.State(name: "Open");

        await _harness.Act(new SceneExpectation("name", "Open"));

        Recorded().Should().Contain(step => step.Expect.Kind == "name");
    }

    [Fact]
    public void A_set_value_step_reading_another_element_is_kept()
    {
        Record(new SceneExpectation("name", "3 results", new ElementLocator(AutomationId: "lblCount")), "invoices");

        Recorded().Should().ContainSingle();
    }

    // An expectation with a locator is read by the real UIA reader, so the step is recorded directly.
    private void Record(SceneExpectation expect, string typed)
    {
        SceneStore.Entry entry = _harness.Observe();
        _harness.Memory.RememberTypedText(Environment.ProcessId, typed);
        VerifiedStepRecorder.Record(
            _harness.Memory, entry, entry.Capture.Elements[0],
            new SceneAction(entry.Id, "e1", "set_value", expect, Text: typed));
    }

    private async Task SetValue(string typed, SceneExpectation expect, string shown)
    {
        _harness.Driver.Pinned = _ => TruthDriver.State(name: shown, value: shown);
        JsonElement result = await _harness.Act(expect, "set_value", typed);
        TruthHarness.Status(result).Should().Be("verified", result.ToString());
    }

    private IEnumerable<string> Skipped() => _harness.Memory.GetSkippedSteps(Environment.ProcessId).Select(s => s.Reason);

    private IReadOnlyList<ProfileStep> Recorded() => _harness.Memory.GetVerifiedSteps(Environment.ProcessId);
}
