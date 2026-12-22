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

using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// Half a surrogate pair in an argument. The lines are written by hand: a client
/// library cannot serialize such a text, it fails before anything is sent.
/// </summary>
public sealed class BrokenTextArgumentTests
{
    private const int CallId = 2;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData("probe_act", """{"name":"x\ud83d"}""", "name")]
    [InlineData("probe_act", """{"name":"\ude00x"}""", "name")]
    [InlineData("probe_read", """{"name":"x\ud83d"}""", "name")]
    [InlineData("probe_act", """{"name":"a","steps":[{"action":"x\ud83d"}]}""", "steps[0].action")]
    [InlineData("probe_act", """{"name":"a","steps":"[{\"action\":\"x\\ud83d\"}]"}""", "steps[0].action")]
    [InlineData("probe_act", """{"name":"a","request":{"x\ud83d":1}}""", "request")]
    [InlineData("get_target", """{"other":"\ud83d"}""", "other")]
    [InlineData("type_into_webview", """{"port":9222,"targetId":"page","text":"x\ud83d","hostProcessId":4}""", "text")]
    [InlineData("run_steps", """{"steps":[{"action":"type","processId":4,"automationId":"X","text":"x\ud83d"}]}""", "steps[0].text")]
    public async Task A_half_surrogate_is_refused_by_name_and_the_tool_is_not_run(
        string tool, string arguments, string path)
    {
        using JsonDocument response = await CallAsync(tool, arguments);

        response.RootElement.TryGetProperty("result", out JsonElement result)
            .Should().BeTrue("a refusal is expected, not {0}", response.RootElement.GetRawText());
        result.GetProperty("isError").GetBoolean().Should().BeTrue();
        using JsonDocument refusal = JsonDocument.Parse(
            result.GetProperty("content")[0].GetProperty("text").GetString()!);
        refusal.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        refusal.RootElement.GetProperty("error").GetString().Should()
            .Contain("half of a surrogate pair").And.Contain($"'{path}'");
        JsonElement data = refusal.RootElement.GetProperty("data");
        data.GetProperty("code").GetString().Should().Be("invalid_arguments");
        data.TryGetProperty("accepted", out _).Should().BeFalse("an empty list would read as: no argument is accepted");
        ProbeTools.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task An_unknown_tool_with_a_broken_text_still_gets_an_answer()
    {
        using JsonDocument response = await CallAsync("no_such_tool", """{"name":"x\ud83d"}""");

        response.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Contain("no_such_tool");
        ProbeTools.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task A_long_argument_name_is_not_echoed_cut_through_a_character()
    {
        string name = new string('a', 63) + "\U0001F600" + "b";

        using JsonDocument response = await CallAsync("probe_act", $"{{\"name\":\"a\",\"{name}\":1}}");

        response.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()
            .Should().Contain("unknown_argument").And.NotContain("\uFFFD").And.NotContain("\\uFFFD");
    }

    private static async Task<JsonDocument> CallAsync(string tool, string arguments)
    {
        ProbeTools.Reset();
        Pipe toServer = new();
        Pipe toClient = new();
        ServiceCollection services = new();
        services.AddLogging();
        Program.RegisterServices(services);
        Program.RegisterMcpServer(services)
            .WithTools<ProbeTools>()
            .WithStreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream());
        await using ServiceProvider provider = services.BuildServiceProvider();
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        lifetime.CancelAfter(Budget);
        Task run = provider.GetRequiredService<McpServer>().RunAsync(lifetime.Token);
        using StreamWriter writer = new(toServer.Writer.AsStream(), new UTF8Encoding(false)) { NewLine = "\n" };
        using StreamReader reader = new(toClient.Reader.AsStream(), Encoding.UTF8);

        await writer.WriteLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"raw","version":"1.0"}}}""");
        await writer.FlushAsync(lifetime.Token);
        await ReadResponseAsync(reader, 1, lifetime.Token);
        await writer.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await writer.WriteLineAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":" + CallId + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" +
            tool + "\",\"arguments\":" + arguments + "}}");
        await writer.FlushAsync(lifetime.Token);
        JsonDocument response = await ReadResponseAsync(reader, CallId, lifetime.Token);

        await lifetime.CancelAsync();
        try
        {
            await run;
        }
        catch (OperationCanceledException)
        {
            // Cancelling is how the server is stopped.
        }
        return response;
    }

    private static async Task<JsonDocument> ReadResponseAsync(StreamReader reader, int id, CancellationToken cancellation)
    {
        while (true)
        {
            string line = await reader.ReadLineAsync(cancellation)
                ?? throw new InvalidOperationException("The server closed its output.");
            JsonDocument message = JsonDocument.Parse(line);
            if (message.RootElement.TryGetProperty("id", out JsonElement responseId) && responseId.GetInt32() == id)
            {
                return message;
            }
            message.Dispose();
        }
    }
}
