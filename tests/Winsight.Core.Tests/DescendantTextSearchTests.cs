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
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class DescendantTextSearchTests
{
    private const int MaxDepth = 5;
    private const int ManyRows = 800;

    [Fact]
    public void A_window_with_many_texts_can_still_prove_a_text_absent()
    {
        (string? found, bool truncated) = Search(Rows(ManyRows), "missing", maxNodes: 2_000);

        found.Should().BeNull();
        truncated.Should().BeFalse();
    }

    [Fact]
    public void A_text_past_many_others_is_found()
    {
        (string? found, _) = Search(Rows(ManyRows), "row 799", maxNodes: 2_000);

        found.Should().Be("row 799");
    }

    [Fact]
    public void A_match_leaves_the_walk_complete_however_large_the_rest_is()
    {
        (string? found, bool truncated) = Search(Rows(ManyRows), "ROW 0", maxNodes: 10);

        found.Should().Be("row 0");
        truncated.Should().BeFalse();
    }

    [Fact]
    public void The_node_limit_marks_the_search_incomplete()
    {
        (string? found, bool truncated) = Search(Rows(ManyRows), "row 799", maxNodes: 10);

        found.Should().BeNull();
        truncated.Should().BeTrue();
    }

    private static Node Rows(int count) =>
        new(null, Enumerable.Range(0, count).Select(i => new Node($"row {i}", [])).ToList());

    private static (string? Found, bool Truncated) Search(Node root, string wanted, int maxNodes)
    {
        bool truncated = false;
        string? found = DescendantTextSearch.Find(
            root, node => node.Children, node => [node.Text], wanted, MaxDepth, maxNodes, () => truncated = true);
        return (found, truncated);
    }

    private sealed record Node(string? Text, IReadOnlyList<Node> Children);
}
