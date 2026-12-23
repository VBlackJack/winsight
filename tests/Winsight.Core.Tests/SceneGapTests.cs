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
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

#pragma warning disable CA2201 // Simulates runtime-originated COM failures.

namespace Winsight.Core.Tests;

/// <summary>A capture remembers every cause of a gap.</summary>
public sealed class SceneGapTests
{
    private const long Window = 42;

    private static readonly WindowIdentity Identity = new(1, Window, new WindowBounds(0, 0, 10, 10));

    private sealed class Node;

    [Fact]
    public void A_later_cause_is_kept_behind_the_first_reason()
    {
        TraversalBudget budget = new(TimeSpan.FromMinutes(1), maxNodes: 1);
        budget.MarkTruncated(TraversalTruncationReasons.ComError);
        budget.TryStep();
        budget.TryStep();

        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
        budget.Gaps.Should().Be(SceneGaps.FailedReads | SceneGaps.Stopped);
    }

    [Fact]
    public void A_failed_branch_is_a_gap_even_when_the_walk_was_already_full()
    {
        TraversalBudget budget = new(TimeSpan.FromMinutes(1));
        budget.MarkTruncated(TraversalTruncationReasons.MaxResults);
        WalkHealth health = new();

        UiaSceneDriver.Walk<Node, Node>(
            [(new Node(), Identity)],
            static _ => throw new COMException("lost"),
            static (element, _, _) => (true, element),
            static () => false,
            budget,
            health);

        budget.Gaps.Should().Be(SceneGaps.Capped | SceneGaps.FailedReads);
    }

    [Theory]
    [InlineData(TraversalTruncationReasons.ComError, SceneGaps.FailedReads)]
    [InlineData(TraversalTruncationReasons.TimeBudget, SceneGaps.Stopped)]
    [InlineData(TraversalTruncationReasons.NodeLimit, SceneGaps.Stopped)]
    [InlineData(TraversalTruncationReasons.MaxResults, SceneGaps.Capped)]
    public void A_capture_has_the_gap_its_reason_names(string reason, SceneGaps gap) =>
        new SceneCapture([], [], true, "uia", TruncationReason: reason).Gaps.Should().Be(gap);
}
