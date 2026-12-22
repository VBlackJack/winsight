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
using ModelContextProtocol.Client;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class LastBatchDiscoveryTests
{
    private const string Member = "lastBatch";

    [Fact]
    public async Task An_agent_is_told_where_the_journal_of_a_lost_batch_is()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        IList<McpClientTool> tools = await server.Client.ListToolsAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using JsonDocument guide = JsonDocument.Parse(AgentExperienceTool.GetWinsightGuide());

        tools.Single(t => t.Name == "run_steps").Description.Should().Contain(Member);
        guide.RootElement.GetProperty("data").GetProperty("errorPolicy").GetProperty("batch_cancelled")
            .GetString().Should().Contain(Member);
        McpServerConfiguration.Instructions.Should().Contain(Member);
        tools.Single(t => t.Name == "get_session_memory").Description.Should().Contain(Member);
    }
}
