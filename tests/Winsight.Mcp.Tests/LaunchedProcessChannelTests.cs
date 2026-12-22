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

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// The real server over real pipes: a launched application must not receive the
/// protocol channel. In-memory streams cannot show this, only process handles can.
/// </summary>
public sealed class LaunchedProcessChannelTests
{
    private const string ServerExecutable = "winsight-mcp.exe";
    private const string ProtocolVersion = "2025-06-18";
    private const int LaunchRequestId = 2;
    private const int LaunchTimeoutMs = 1000;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan EndOfStreamBudget = TimeSpan.FromSeconds(3);

    [Fact]
    public async Task A_launched_application_neither_writes_on_the_channel_nor_keeps_it_open()
    {
        UnlockedSession.Require();
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        ProcessStartInfo startInfo = new(Path.Combine(AppContext.BaseDirectory, ServerExecutable))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        // A host setting such as the yield-to-user policy would refuse the launch.
        foreach (string name in startInfo.Environment.Keys
                     .Where(key => key.StartsWith("WINSIGHT_", StringComparison.OrdinalIgnoreCase))
                     .ToList())
        {
            startInfo.Environment.Remove(name);
        }

        using Process server = Process.Start(startInfo)!;
        Process? launched = null;
        try
        {
            server.ErrorDataReceived += static (_, _) => { };
            server.BeginErrorReadLine();
            List<string> received = [];

            await SendAsync(server, new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = ProtocolVersion,
                    capabilities = new { },
                    clientInfo = new { name = "channel-test", version = "1.0" },
                },
            });
            await ReadResponseAsync(server, 1, received, cancellation);
            await SendAsync(server, new { jsonrpc = "2.0", method = "notifications/initialized" });

            string shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            await SendAsync(server, new
            {
                jsonrpc = "2.0",
                id = LaunchRequestId,
                method = "tools/call",
                @params = new
                {
                    name = "launch_app",
                    arguments = new
                    {
                        path = shell,
                        arguments = "/c \"echo MARKER & ping -n 9 127.0.0.1\"",
                        timeoutMs = LaunchTimeoutMs,
                        setAsTarget = false,
                    },
                },
            });
            string response = await ReadResponseAsync(server, LaunchRequestId, received, cancellation);

            using JsonDocument document = JsonDocument.Parse(response);
            string text = document.RootElement.GetProperty("result").GetProperty("content")[0]
                .GetProperty("text").GetString()!;
            using JsonDocument outcome = JsonDocument.Parse(text);
            JsonElement data = outcome.RootElement.GetProperty("data");
            data.GetProperty("code").GetString().Should().Be("window_timeout", because: text);
            launched = Process.GetProcessById(data.GetProperty("processId").GetInt32());

            server.Kill();
            Task<string> remaining = server.StandardOutput.ReadToEndAsync(cancellation);
            Task finished = await Task.WhenAny(remaining, Task.Delay(EndOfStreamBudget, cancellation));

            finished.Should().BeSameAs(remaining, "the launched application must not hold the channel open");
            launched.HasExited.Should().BeFalse("the check means nothing once the application has ended");
            received.AddRange((await remaining).Split('\n', StringSplitOptions.RemoveEmptyEntries));
            foreach (string line in received)
            {
                Action parse = () => JsonDocument.Parse(line).Dispose();
                parse.Should().NotThrow($"only protocol messages may reach stdout, got: {line}");
            }
        }
        finally
        {
            KillTree(launched);
            launched?.Dispose();
            KillTree(server);
        }
    }

    private static async Task SendAsync(Process server, object message)
    {
        await server.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message));
        await server.StandardInput.FlushAsync();
    }

    private static async Task<string> ReadResponseAsync(
        Process server, int id, List<string> received, CancellationToken cancellation)
    {
        while (true)
        {
            string line = await server.StandardOutput.ReadLineAsync(cancellation).AsTask()
                .WaitAsync(Patience, cancellation)
                ?? throw new InvalidOperationException("The server closed its output.");
            received.Add(line);
            if (line.StartsWith('{'))
            {
                using JsonDocument document = JsonDocument.Parse(line);
                if (document.RootElement.TryGetProperty("id", out JsonElement responseId)
                    && responseId.GetInt32() == id)
                {
                    return line;
                }
            }
        }
    }

    private static void KillTree(Process? process)
    {
        if (process is null)
        {
            return;
        }
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }
    }
}
