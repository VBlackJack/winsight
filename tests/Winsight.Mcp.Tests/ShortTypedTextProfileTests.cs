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

/// <summary>A typed text of a few characters drops a step only when the step really quotes it.</summary>
public sealed class ShortTypedTextProfileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
    private readonly TruthHarness _harness = new();
    // The stop switch of the person must not decide these tests.
    private readonly GuardrailScope _scope = new();

    public void Dispose()
    {
        _scope.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(" ", "File saved", true)]
    [InlineData("5", "15", true)]
    [InlineData("5", "A5B", true)]
    [InlineData("123", "Code: 123", false)]
    [InlineData("5", "5", false)]
    [InlineData("5", "15, then 5", false)]
    public async Task A_short_typed_text_counts_only_where_it_stands_alone(string typed, string expected, bool saved)
    {
        _harness.Memory.RememberTypedText(Environment.ProcessId, typed);
        _harness.Driver.Pinned = _ => TruthDriver.State(name: expected);
        JsonElement result = await _harness.Act(new SceneExpectation("name", expected));
        TruthHarness.Status(result).Should().Be("verified", result.ToString());

        JsonElement profile = GuardrailScope.Parse(ApplicationProfileTool.SaveVerifiedHistory(
            new ApplicationProfiles(_directory), new SessionTarget(), _harness.Memory, "short",
            Environment.ProcessId));

        bool skipped = profile.TryGetProperty("data", out JsonElement data) &&
            data.TryGetProperty("skippedSteps", out _);
        skipped.Should().Be(!saved, profile.ToString());
    }
}
