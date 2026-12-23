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

using System.Runtime.InteropServices;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class SceneTruthTests
{
    private const int UnspecifiedFailure = unchecked((int)0x80004005);
    private const long RootHandle = 0x100;
    private const long ChildHandle = 0x200;
    private const long DialogHandle = 0x300;
    private static readonly WindowIdentity Window = new(1, RootHandle, new WindowBounds(0, 0, 800, 600));

    // A child window is rooted at its frame; an owned dialog is its own root.
    private static long RootOf(long handle) => handle == ChildHandle ? RootHandle : handle;

    [Theory]
    [InlineData(0, false)]
    [InlineData(RootHandle, false)]
    [InlineData(ChildHandle, false)]
    [InlineData(DialogHandle, true)]
    public void Only_another_top_level_window_is_a_separate_root(long handle, bool expected)
    {
        NestedWindowRule.IsSeparateRoot(handle, RootHandle, RootOf).Should().Be(expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_branch_that_cannot_be_read_truncates_the_walk(bool comFailure)
    {
        Exception failure = comFailure ? Marshal.GetExceptionForHR(UnspecifiedFailure) ?? new TimeoutException() : new InvalidOperationException("gone");

        (TraversalBudget budget, List<string> visited) = WalkTree(node => node == "broken" ? throw failure : Children(node));

        visited.Should().Equal("root", "broken", "intact", "leaf");
        budget.IsTruncated.Should().BeTrue();
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void A_walk_that_read_everything_is_not_truncated()
    {
        (TraversalBudget budget, List<string> visited) = WalkTree(Children);

        visited.Should().Equal("root", "broken", "intact", "lost", "leaf");
        budget.IsTruncated.Should().BeFalse();
    }

    [Theory]
    [InlineData(512, null)]
    [InlineData(513, 513)]
    public void A_text_reports_its_full_length_only_when_cut(int length, int? expected)
    {
        string? clipped = UiaSceneDriver.Clip(new string('a', length), out int? fullLength);

        clipped.Should().HaveLength(Math.Min(length, UiaSceneDriver.MaximumText));
        fullLength.Should().Be(expected);
    }

    [Fact]
    public void The_lengths_appear_in_json_only_for_a_cut_text()
    {
        SceneElement uncut = Element("e1", "Save");

        JsonSerializer.Serialize(uncut).Should().NotContain("Length");
        JsonSerializer.Serialize(uncut with { NameLength = 600, ValueLength = 700 })
            .Should().Contain("\"NameLength\":600").And.Contain("\"ValueLength\":700");
    }

    [Fact]
    public void The_default_search_reaches_past_the_first_page()
    {
        PagedDriver driver = new(500);

        SceneCapture capture = ((ISceneDriver)driver).CaptureMatching(1, null, new ElementLocator(AutomationId: "id450"));

        capture.Elements.Should().ContainSingle().Which.Name.Should().Be("item 450");
        capture.Truncated.Should().BeFalse();
        driver.Maximum.Should().Be(UiaDefaults.MaxTraversalNodes);
    }

    [Fact]
    public void The_default_search_keeps_every_match_and_the_truncation()
    {
        PagedDriver driver = new(500, truncationReason: TraversalTruncationReasons.TimeBudget);

        SceneCapture capture = ((ISceneDriver)driver).CaptureMatching(1, null, new ElementLocator(ControlType: "button"));

        capture.Elements.Should().HaveCount(500);
        capture.TruncationReason.Should().Be(TraversalTruncationReasons.TimeBudget);
    }

    [Fact]
    public void A_driver_that_cannot_read_back_answers_null()
    {
        ((ISceneDriver)new PagedDriver(1)).ReadPinned(1, Element("e1", "Save")).Should().BeNull();
    }

    [Fact]
    public void A_target_is_disabled_only_when_nothing_else_differs()
    {
        SceneElement observed = Element("e1", "Save");

        UiaSceneDriver.Compare(observed, observed).Should().Be(TargetState.Found);
        UiaSceneDriver.Compare(observed, observed with { Enabled = false }).Should().Be(TargetState.Disabled);
        UiaSceneDriver.Compare(observed, observed with { Enabled = false, Name = "Saving" }).Should().Be(TargetState.Changed);
        UiaSceneDriver.Compare(observed, observed with { Bounds = new WindowBounds(1, 0, 10, 10) }).Should().Be(TargetState.Changed);
    }

    [Fact]
    public void A_disabled_target_has_its_own_code()
    {
        OperationResult refusal = UiaSceneDriver.Refusal(TargetState.Disabled, "stale: changed.");

        refusal.Error.Should().Be("stale: target is disabled.");
        JsonSerializer.Serialize(refusal.Data).Should().Be("{\"code\":\"target_disabled\"}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_target_gone_or_changed_keeps_the_stale_text(bool gone)
    {
        OperationResult refusal = UiaSceneDriver.Refusal(gone ? TargetState.Gone : TargetState.Changed, "stale: changed.");

        refusal.Error.Should().Be("stale: changed.");
        refusal.Data.Should().BeNull();
    }

    private static string[] Children(string node) => node switch
    {
        "root" => ["broken", "intact"],
        "broken" => ["lost"],
        "intact" => ["leaf"],
        _ => [],
    };

    private static (TraversalBudget Budget, List<string> Visited) WalkTree(Func<string, string[]> readChildren)
    {
        TraversalBudget budget = new(TimeSpan.FromMinutes(1));
        List<string> visited = new();
        UiaSceneDriver.Walk<string, string>(
            [("root", Window)],
            readChildren,
            (node, _, _) => { visited.Add(node); return (true, node); },
            () => false,
            budget,
            new WalkHealth());
        return (budget, visited);
    }

    private static SceneElement Element(string reference, string name, string? automationId = null) => new(
        reference, "uia", "Button", name, null, true, true, false, null, new WindowBounds(0, 0, 10, 10), ["activate"],
        Window, new ElementLocator(AutomationId: automationId, Name: automationId is null ? name : null, ControlType: "Button"),
        "1." + reference);

    private sealed class PagedDriver(int count, string? truncationReason = null) : ISceneDriver
    {
        public int Maximum { get; private set; }

        public SceneCapture Capture(
            int processId, string? title, int maximum, TimeSpan? timeBudget = null, TimeProvider? timeProvider = null)
        {
            Maximum = maximum;
            SceneElement[] elements = Enumerable.Range(1, count)
                .Take(maximum)
                .Select(i => Element($"e{i}", $"item {i}", $"id{i}"))
                .ToArray();
            return new SceneCapture([], elements, truncationReason is not null, "uia", TruncationReason: truncationReason);
        }

        public OperationResult Act(
            SceneElement node, SceneAction action, IReadOnlyList<SceneElement> additional, Action beforeDispatch) =>
            OperationResult.Ok();
    }
}
