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
using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Winsight.Mcp.Tests;

public sealed record ProbeInner(string Kind, string? Expected = null);

public sealed record ProbeRequest(string Target, ProbeInner Expect);

public sealed record ProbeStep(string Action, int? Index = null);

/// <summary>Side-effect free tools registered next to the real ones, to observe what reaches a tool body.</summary>
[McpServerToolType]
internal sealed class ProbeTools
{
    public static int Invocations { get; private set; }

    public static void Reset() => Invocations = 0;

    [McpServerTool(Name = "probe_act", ReadOnly = false)]
    [Description("Test probe that acts.")]
    public static string Act(string name, int count = 0, double ratio = 0, bool flag = false, int[]? values = null,
        ProbeRequest? request = null, IReadOnlyList<ProbeStep>? steps = null) =>
        Echo(name, count, ratio, flag, values, request, steps);

    [McpServerTool(Name = "probe_read", ReadOnly = true)]
    [Description("Test probe that only reads.")]
    public static string Read(string name, int count = 0) => Echo(name, count);

    private static string Echo(params object?[] received)
    {
        Invocations++;
        return JsonSerializer.Serialize(received);
    }
}

/// <summary>The real server registration, driven by a real client over in-memory streams.</summary>
internal sealed class InMemoryServer : IAsyncDisposable
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    private readonly ServiceProvider _provider;
    private readonly CancellationTokenSource _lifetime;
    private readonly Task _run;

    private InMemoryServer(ServiceProvider provider, McpClient client, CancellationTokenSource lifetime, Task run)
    {
        _provider = provider;
        Client = client;
        _lifetime = lifetime;
        _run = run;
    }

    public McpClient Client { get; }

    public static async Task<InMemoryServer> StartAsync(Action<IServiceCollection>? overrides = null)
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
        overrides?.Invoke(services);
        ServiceProvider provider = services.BuildServiceProvider();
        CancellationTokenSource lifetime = new(Budget);
        Task run = provider.GetRequiredService<McpServer>().RunAsync(lifetime.Token);
        McpClient client = await McpClient.CreateAsync(
            new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()),
            cancellationToken: lifetime.Token);
        return new InMemoryServer(provider, client, lifetime, run);
    }

    public async Task<CallToolResult> CallAsync(string tool, string argumentsJson)
    {
        using JsonDocument document = JsonDocument.Parse(argumentsJson);
        Dictionary<string, object?> arguments = document.RootElement.EnumerateObject()
            .ToDictionary(property => property.Name, property => (object?)property.Value.Clone());
        return await Client.CallToolAsync(tool, arguments, cancellationToken: _lifetime.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _lifetime.CancelAsync();
        try
        {
            await _run;
        }
        catch (OperationCanceledException)
        {
            // Expected: cancelling is how the server is stopped.
        }
        _lifetime.Dispose();
        await _provider.DisposeAsync();
    }
}
