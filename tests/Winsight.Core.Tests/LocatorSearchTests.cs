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
using FlaUI.Core.Definitions;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class LocatorSearchTests
{
    private const int UnspecifiedFailure = unchecked((int)0x80004005);
    private const long RootHandle = 0x100;
    private const long DialogHandle = 0x300;
    private static readonly WindowIdentity Window = new(1, RootHandle, new WindowBounds(0, 0, 800, 600));
    private static readonly ElementLocator Delete = new(Name: "Delete");

    [Fact]
    public void A_namesake_that_cannot_be_read_leaves_the_single_match_unproven()
    {
        Node first = new("Delete");
        Node second = new("Delete") { NameFailure = ComFailure() };

        (List<Node> matches, TraversalBudget budget) = Search(new Node("root", first, second), Delete);

        matches.Should().Equal(first);
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Theory]
    [InlineData(typeof(COMException))]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(NotSupportedException))]
    public void A_node_that_cannot_be_compared_is_no_proof_of_absence(Type failure)
    {
        Node unread = new("Delete") { NameFailure = (Exception)Activator.CreateInstance(failure)! };

        (List<Node> matches, TraversalBudget budget) = Search(new Node("root", unread), Delete);

        matches.Should().BeEmpty();
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void The_walk_continues_below_a_node_that_cannot_be_compared()
    {
        Node child = new("Delete");
        Node unread = new("panel", child) { NameFailure = ComFailure() };

        (List<Node> matches, _) = Search(new Node("root", unread), Delete);

        matches.Should().Equal(child);
    }

    [Fact]
    public void A_window_that_cannot_be_told_from_an_owned_dialog_is_not_walked()
    {
        Node dialog = new("dialog", new Node("Delete"))
        {
            Type = ControlType.Window,
            HandleFailure = ComFailure(),
        };

        (List<Node> matches, TraversalBudget budget) = Search(new Node("root", dialog), Delete);

        matches.Should().BeEmpty();
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void An_owned_dialog_is_left_to_its_own_walk()
    {
        Node dialog = new("dialog", new Node("Delete")) { Type = ControlType.Window, Handle = DialogHandle };

        (List<Node> matches, TraversalBudget budget) = Search(new Node("root", dialog), Delete);

        matches.Should().BeEmpty();
        budget.IsTruncated.Should().BeFalse();
    }

    [Fact]
    public void A_descendant_text_search_stops_at_the_time_budget()
    {
        SteppingClock clock = new();
        Node[] children = Enumerable.Range(0, 100).Select(i => new Node($"line {i}")).ToArray();
        int reads = 0;

        (List<Node> matches, TraversalBudget budget) = Search(
            new Node("root", children),
            new ElementLocator(DescendantText: "absent"),
            clock,
            node => { reads++; clock.Advance(TimeSpan.FromSeconds(1)); return node.Name; });

        matches.Should().BeEmpty();
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.TimeBudget);
        reads.Should().BeLessThan(20);
    }

    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(NotSupportedException))]
    public void A_refusal_inside_a_descendant_text_search_truncates_instead_of_throwing(Type failure)
    {
        Node broken = new("panel") { ChildrenFailure = (Exception)Activator.CreateInstance(failure)! };

        (List<Node> matches, TraversalBudget budget) = Search(
            new Node("root", broken), new ElementLocator(DescendantText: "absent"));

        matches.Should().BeEmpty();
        budget.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void A_disabled_additional_target_is_named_as_such()
    {
        UiaSceneDriver.AdditionalRefusal(TargetState.Disabled).Error
            .Should().Be("stale: an additional target is disabled.");
        UiaSceneDriver.AdditionalRefusal(TargetState.Changed).Error
            .Should().Be("stale: an additional target changed.");
    }

    private static Exception ComFailure() =>
        Marshal.GetExceptionForHR(UnspecifiedFailure) ?? new TimeoutException();

    private static (List<Node> Matches, TraversalBudget Budget) Search(
        Node root, ElementLocator target, TimeProvider? clock = null, Func<Node, string>? readName = null)
    {
        NodeReads<Node> reads = new(
            ControlType: node => node.Type,
            WindowHandle: node => node.HandleFailure is { } failure ? throw failure : node.Handle,
            AutomationId: _ => string.Empty,
            Name: readName ?? (node => node.NameFailure is { } failure ? throw failure : node.Name),
            ClassName: _ => string.Empty,
            Value: _ => null,
            Children: node => node.ChildrenFailure is { } failure ? throw failure : node.Children);
        TraversalBudget budget = new(TimeSpan.FromSeconds(10), timeProvider: clock);
        List<Node> matches = new();
        UiaSceneDriver.Search(
            [(root, Window)], reads, target, handle => handle, (node, _, _) => matches.Add(node), budget, new WalkHealth());
        return (matches, budget);
    }

    private sealed class Node(string name, params Node[] children)
    {
        public string Name { get; } = name;

        public Node[] Children { get; } = children;

        public ControlType Type { get; init; } = ControlType.Button;

        public long Handle { get; init; }

        public Exception? NameFailure { get; init; }

        public Exception? HandleFailure { get; init; }

        public Exception? ChildrenFailure { get; init; }
    }

    private sealed class SteppingClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan step) => _ticks += step.Ticks;
    }
}
