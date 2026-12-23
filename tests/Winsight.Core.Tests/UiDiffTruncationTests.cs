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

using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class UiDiffTruncationTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_truncated_side_cannot_claim_no_change(bool beforeTruncated, bool afterTruncated)
    {
        UiChange change = UiDiffer.Diff(Snapshot(beforeTruncated), Snapshot(afterTruncated));

        change.Verdict.Should().Be("inconclusive");
    }

    [Fact]
    public void An_element_missing_from_a_truncated_after_side_is_not_removed()
    {
        UiChange change = UiDiffer.Diff(Snapshot(false, Button("Save")), Snapshot(true));

        change.ElementsRemoved.Should().BeEmpty();
        change.Verdict.Should().Be(UiDiffer.VerdictInconclusive);
    }

    [Fact]
    public void An_element_missing_from_a_truncated_before_side_is_not_added()
    {
        UiChange change = UiDiffer.Diff(Snapshot(true), Snapshot(false, Button("Save")));

        change.ElementsAdded.Should().BeEmpty();
        change.Verdict.Should().Be(UiDiffer.VerdictInconclusive);
    }

    [Fact]
    public void An_element_of_a_window_that_opened_is_added_although_the_before_side_was_truncated()
    {
        UiChange change = UiDiffer.Diff(Snapshot(true), Snapshot(false, Button("Save")) with { Windows = [App(1)] });

        change.ElementsAdded.Should().ContainSingle();
    }

    [Fact]
    public void An_element_of_a_window_that_closed_is_removed_although_the_after_side_was_truncated()
    {
        UiChange change = UiDiffer.Diff(Snapshot(false, Button("Save")) with { Windows = [App(1)] }, Snapshot(true));

        change.ElementsRemoved.Should().ContainSingle();
    }

    [Fact]
    public void A_new_window_under_a_title_already_there_does_not_add_to_a_truncated_side()
    {
        UiChange change = UiDiffer.Diff(
            Snapshot(true) with { Windows = [App(1)] },
            Snapshot(false, Button("Save")) with { Windows = [App(1), App(2)] });

        change.ElementsAdded.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Elements_that_share_a_key_are_not_compared_with_a_truncated_side(
        bool beforeTruncated, bool afterTruncated)
    {
        UiSnapshot before = Snapshot(beforeTruncated, Button("Sync") with { ToggleState = "Off" }, Button("Sync"));
        UiSnapshot after = Snapshot(afterTruncated, Button("Sync") with { ToggleState = "On" });

        UiChange change = UiDiffer.Diff(before, after);

        change.ElementsChanged.Should().BeEmpty();
    }

    private static WindowDescriptor App(long handle) =>
        new(1, handle, "App", "app", IsForeground: false, 0, 0, 10, 10);

    private static UiInteractable Button(string name) => new(
        "Button", name, name, null, null, null, true, true, 0, 0, 10, 10, "App", name);

    private static UiSnapshot Snapshot(bool truncated, params UiInteractable[] elements) =>
        new([], elements, truncated, truncated ? TraversalTruncationReasons.TimeBudget : null);
}
