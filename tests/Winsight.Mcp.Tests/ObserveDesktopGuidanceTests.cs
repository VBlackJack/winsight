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
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>An agent that does not know what is open is told where to look.</summary>
public sealed class ObserveDesktopGuidanceTests
{
    private const string ToolName = "observe_desktop";

    [Fact]
    public void The_instructions_name_observe_desktop_in_their_first_step()
    {
        string firstStep = McpServerConfiguration.Instructions.Split('\n')
            .Single(line => line.StartsWith("1. ", StringComparison.Ordinal));

        firstStep.Should().Contain($"{ToolName} lists every window and monitor (full tool profile)");
        McpServerConfiguration.CompactToolNames.Should().NotContain(ToolName);
    }

    [Fact]
    public void The_recommended_loop_of_the_guide_starts_with_it()
    {
        using JsonDocument guide = JsonDocument.Parse(AgentExperienceTool.GetWinsightGuide());

        guide.RootElement.GetProperty("data").GetProperty("defaultLoop")[0].GetString()
            .Should().StartWith($"{ToolName} (full tool profile) if you do not know what is open; launch_app");
    }
}
