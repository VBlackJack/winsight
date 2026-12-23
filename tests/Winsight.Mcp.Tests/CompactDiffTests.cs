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

/// <summary>The diffs of a compact observation have a size of their own.</summary>
public sealed class CompactDiffTests
{
    private const int Elements = 1000;
    private const int LongName = 512;
    private const int NameLimit = 80;
    private const int DiffBudget = 4_000;
    // The observation budget, one diff and the rest of the answer.
    private const int AnswerLimit = 46_000;
    private static readonly SceneExpectation AnyChange = new("any_change");

    [Fact]
    public async Task A_compact_answer_stays_under_a_fixed_length()
    {
        (string raw, JsonElement result) = await Replace(compact: true, observeAfter: true);

        TruthHarness.Status(result).Should().Be("verified");
        raw.Length.Should().BeLessThan(AnswerLimit);
        JsonElement diff = result.GetProperty("diff");
        diff.GetRawText().Length.Should().BeLessThanOrEqualTo(DiffBudget);
        diff.GetProperty("hasChanges").GetBoolean().Should().BeTrue();
        int kept = diff.GetProperty("elementsAdded").GetArrayLength();
        kept.Should().BePositive();
        (kept + diff.GetProperty("omitted").GetProperty("elementsAdded").GetInt32()).Should().Be(Elements);
        diff.GetProperty("elementsRemoved").GetArrayLength().Should().BePositive();
        string line = diff.GetProperty("elementsAdded")[0].GetString()!;
        (line.LastIndexOf('"') - line.IndexOf('"') - 1).Should().Be(NameLimit);
    }

    [Fact]
    public async Task The_evidence_beside_a_diff_is_reduced_to_counts()
    {
        (_, JsonElement result) = await Replace(compact: true, observeAfter: true);

        JsonElement evidence = result.GetProperty("evidence");
        evidence.GetProperty("elementsAdded").GetInt32().Should().Be(Elements);
        evidence.GetProperty("elementsRemoved").GetInt32().Should().Be(Elements);
        evidence.GetProperty("windowsAdded").GetInt32().Should().Be(0);
        evidence.GetProperty("hasChanges").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task The_evidence_without_a_diff_has_the_same_budget()
    {
        (_, JsonElement result) = await Replace(compact: true, observeAfter: false);

        JsonElement evidence = result.GetProperty("evidence");
        evidence.GetRawText().Length.Should().BeLessThanOrEqualTo(DiffBudget);
        evidence.GetProperty("elementsAdded").GetArrayLength().Should().BePositive();
    }

    [Fact]
    public async Task A_json_answer_keeps_every_line_of_both_diffs()
    {
        (_, JsonElement result) = await Replace(compact: false, observeAfter: true);

        foreach (string member in new[] { "diff", "evidence" })
        {
            JsonElement diff = result.GetProperty(member);
            diff.GetProperty("elementsAdded").GetArrayLength().Should().Be(Elements);
            diff.GetProperty("elementsAdded")[0].GetString()!.Length.Should().BeGreaterThan(LongName);
            diff.TryGetProperty("omitted", out _).Should().BeFalse();
        }
    }

    private static async Task<(string Raw, JsonElement Result)> Replace(bool compact, bool observeAfter)
    {
        WindowedHarness harness = new();
        Fill(harness, "a");
        harness.Driver.OnAct = () => Fill(harness, "b");
        SceneStore.Entry entry = VerifiedSceneTool.Capture(
            harness.Store, Environment.ProcessId, title: null, Elements, compact: compact);
        SceneAction request = new(entry.Id, "e1", "activate", AnyChange, TimeoutMs: 1, ObserveAfter: observeAfter);
        string raw = await VerifiedSceneTool.Execute(harness.Store, request, TestContext.Current.CancellationToken);
        return (raw, GuardrailScope.Parse(raw));
    }

    private static void Fill(WindowedHarness harness, string prefix)
    {
        harness.Driver.Elements.Clear();
        for (int i = 1; i <= Elements; i++)
        {
            harness.Driver.Elements.Add(
                WindowedDriver.Element("e" + i, "Button", new string(prefix[0], LongName)) with { Identity = prefix + i });
        }
    }
}
