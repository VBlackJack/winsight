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
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>An action cancelled after it started keeps the data that says why.</summary>
public sealed class CodedRefusalDataTests
{
    [Theory]
    [InlineData("stopped_by_user")]
    [InlineData("point_occluded")]
    public async Task A_cancelled_action_keeps_its_code(string code)
    {
        TruthHarness harness = new();
        harness.Driver.OnAct = dispatch =>
        {
            dispatch();
            return OperationResult.FailureWith($"{code}: cancelled before the drop.", new { code, retryable = false });
        };

        JsonElement result = await harness.Act(new SceneExpectation("exists", Locator: new("save")));

        TruthHarness.Status(result).Should().Be("dispatched_unconfirmed");
        JsonElement data = result.GetProperty("data");
        data.GetProperty("code").GetString().Should().Be(code, result.ToString());
        data.GetProperty("retryable").GetBoolean().Should().BeFalse();
    }
}
