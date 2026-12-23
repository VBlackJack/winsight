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
using Winsight.Core.Modules.Lifecycle;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class LaunchVariablesTests
{
    private const string Secret = "s3cr3t-value";

    private static string? Validate(params (string Name, string? Value)[] variables) =>
        LaunchVariables.Validate(variables.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal));

    [Fact]
    public void Ordinary_variables_and_removals_are_accepted() =>
        Validate(("A", Secret), ("B", null), ("C", string.Empty)).Should().BeNull();

    [Theory]
    [InlineData("")]
    [InlineData("A=" + Secret)]
    [InlineData("A\0B")]
    public void A_name_that_cannot_be_set_is_refused(string name) =>
        Validate((name, "1")).Should().NotBeNull().And.NotContain(Secret);

    [Fact]
    public void Names_differing_only_by_case_are_refused() =>
        Validate(("Token", Secret), ("TOKEN", Secret)).Should().Contain("TOKEN").And.NotContain(Secret);

    [Fact]
    public void A_value_holding_nul_is_refused_without_being_quoted() =>
        Validate(("A", Secret + "\0")).Should().Contain("\"A\"").And.NotContain(Secret);

    [Fact]
    public void Too_many_entries_or_characters_are_refused()
    {
        Dictionary<string, string?> many = Enumerable.Range(0, LaunchVariables.MaxEntries + 1)
            .ToDictionary(i => $"V{i}", _ => (string?)"1");

        LaunchVariables.Validate(many).Should().Contain("entries");
        Validate(("A", new string('x', LaunchVariables.MaxCharacters))).Should().Contain("characters");
        Validate(("A", new string('x', LaunchVariables.MaxCharacters - 1))).Should().BeNull();
    }

    [Fact]
    public void Names_are_sorted_and_omitted_when_there_is_none()
    {
        LaunchVariables.Names(new Dictionary<string, string?> { ["b"] = "1", ["A"] = null })
            .Should().Equal("A", "b");
        LaunchVariables.Names(new Dictionary<string, string?>()).Should().BeNull();
    }
}
