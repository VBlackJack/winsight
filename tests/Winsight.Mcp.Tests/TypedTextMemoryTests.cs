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
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Winsight.Core.Models;
using Winsight.Core.Modules.WebView2;
using Winsight.Core.Modules.Processes;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// Every text a tool types is remembered, so that a saved profile leaves out a
/// step quoting it. The target does not exist: nothing reaches a window.
/// </summary>
public sealed class TypedTextMemoryTests : IDisposable
{
    private const int GonePid = 999_999_860;
    private const string Secret = "hunter2-secret";

    private readonly GuardrailScope _scope = new GuardrailScope();
    private readonly SessionMemory _memory = new();

    public TypedTextMemoryTests()
    {
        _scope.Set(ToolAccessPolicy.DryRunVariable, null);
        ToolAccessPolicy.IsOwnHost = _ => false;
    }

    public void Dispose() => _scope.Dispose();

    [Theory]
    [InlineData("type_text", """{"text":"hunter2-secret","automationId":"x","processId":999999860}""")]
    [InlineData("type_keys", """{"text":"hunter2-secret","processId":999999860}""")]
    [InlineData("type_and_assert", """{"text":"hunter2-secret","operator":"equals","automationId":"x","processId":999999860}""")]
    [InlineData("run_steps", """{"processId":999999860,"steps":[{"action":"type_keys","text":"hunter2-secret"}]}""")]
    [InlineData("run_steps", """{"processId":999999860,"steps":[{"action":"type","automationId":"x","text":"hunter2-secret"}]}""")]
    [InlineData("act_and_observe", """{"processId":999999860,"step":{"action":"type","automationId":"x","text":"hunter2-secret"}}""")]
    public async Task A_typed_text_is_remembered(string tool, string arguments)
    {
        UnlockedSession.Require();
        _scope.Set("WINSIGHT_YIELD_TO_USER_MS", null);
        await using InMemoryServer server = await StartAsync();

        await server.CallAsync(tool, arguments);

        _memory.GetTypedTexts(GonePid).Should().Equal(Secret);
    }

    [Theory]
    [InlineData("type_text", """{"text":"hunter2-secret","automationId":"x","processId":999999860}""")]
    [InlineData("run_steps", """{"processId":999999860,"steps":[{"action":"type_keys","text":"hunter2-secret"}]}""")]
    public async Task A_dry_run_remembers_nothing(string tool, string arguments)
    {
        _scope.Set(ToolAccessPolicy.DryRunVariable, "1");
        await using InMemoryServer server = await StartAsync();

        await server.CallAsync(tool, arguments);

        _memory.GetTypedTexts(GonePid).Should().BeEmpty();
    }

    [Fact]
    public async Task Text_typed_into_a_web_view_is_remembered()
    {
        UnlockedSession.Require();
        _scope.Set("WINSIGHT_YIELD_TO_USER_MS", null);
        // A scripted WebView2 child listening on a port nothing serves: the send fails after the checks.
        const int viewPid = GonePid - 1;
        const int port = 1;
        WebView2Detector detector = new(
            (out IReadOnlyList<ProcessTableEntry> entries, out int error) =>
            {
                entries = [new(viewPid, GonePid, WebView2Detector.WebView2ProcessName)];
                error = 0;
                return true;
            },
            _ => $"--remote-debugging-port={port}",
            () => new Dictionary<int, HashSet<int>> { [port] = [viewPid] });
        await using InMemoryServer server = await StartAsync(services => services.AddSingleton(detector));

        await server.CallAsync(
            "type_into_webview",
            """{"port":1,"targetId":"t","text":"hunter2-secret","hostProcessId":999999860}""");

        _memory.GetTypedTexts(GonePid).Should().Equal(Secret);
    }

    [Fact]
    public async Task The_published_schemas_do_not_show_the_memory()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        foreach (McpClientTool tool in tools)
        {
            tool.JsonSchema.TryGetProperty("properties", out JsonElement properties);
            properties.ValueKind.Should().Be(JsonValueKind.Object, tool.Name);
            properties.TryGetProperty("memory", out _).Should().BeFalse(tool.Name);
        }
    }

    private Task<InMemoryServer> StartAsync(Action<IServiceCollection>? more = null) =>
        InMemoryServer.StartAsync(services =>
        {
            services.AddSingleton(_memory);
            more?.Invoke(services);
        });
}
