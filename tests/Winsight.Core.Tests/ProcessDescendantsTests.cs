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
using Winsight.Core.Modules.Processes;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class ProcessDescendantsTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Descendants_are_followed_and_a_child_older_than_its_parent_is_not_one()
    {
        ProcessTableEntry[] entries =
        [
            new(1, 0, "root"), new(2, 1, "child"), new(3, 2, "grandchild"), new(4, 1, "older"),
            new(5, 4, "below-older"), new(6, 1, "unreadable"), new(7, 9, "stranger"),
        ];
        Dictionary<int, int> startedAfter = new() { [1] = 10, [2] = 20, [3] = 30, [4] = 5, [5] = 40, [7] = 50 };

        IReadOnlyList<int> found = ProcessDescendants.Walk(
            entries, 1, id => startedAfter.TryGetValue(id, out int seconds) ? Start.AddSeconds(seconds) : null);

        found.Should().BeEquivalentTo([2, 6, 3]);
    }
}
