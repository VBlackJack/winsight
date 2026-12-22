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

using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using Winsight.Core.Modules.Cdp;

namespace Winsight.Core.Tests;

/// <summary>A scripted CDP page endpoint on the loopback that records the commands it receives.</summary>
internal sealed class FakeCdpEndpoint : IAsyncDisposable
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(20);

    private readonly HttpListener _listener;
    private readonly int _port;
    private readonly CancellationTokenSource _lifetime = new(Budget);
    private readonly List<string> _received = [];
    private readonly Action<string>? _onCommand;
    private readonly Func<string, bool>? _replies;
    private readonly Task _serve;

    private FakeCdpEndpoint(HttpListener listener, int port, Action<string>? onCommand, Func<string, bool>? replies)
    {
        _replies = replies;
        _onCommand = onCommand;
        _listener = listener;
        _port = port;
        _serve = ServeAsync();
    }

    /// <summary>The port the endpoint listens on.</summary>
    public int Port => _port;

    /// <summary>Whether a client has connected.</summary>
    public bool Connected { get; private set; }

    /// <param name="onCommand">Runs on each command, before its reply.</param>
    /// <param name="replies">Says which commands get a reply; all of them by default.</param>
    public static FakeCdpEndpoint Start(Action<string>? onCommand = null, Func<string, bool>? replies = null)
    {
        TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        HttpListener listener = new();
        listener.Prefixes.Add($"http://{CdpDefaults.Host}:{port}/");
        listener.Start();
        return new FakeCdpEndpoint(listener, port, onCommand, replies);
    }

    public Task<CdpClient> ConnectAsync() =>
        CdpClient.ConnectAsync(_port, "page", cancellationToken: _lifetime.Token);

    /// <summary>The commands received, once the client has closed the connection.</summary>
    public async Task<IReadOnlyList<string>> ReceivedAsync()
    {
        await _serve;
        return _received;
    }

    public async ValueTask DisposeAsync()
    {
        // Nobody may ever have connected: stop waiting rather than run out the budget.
        if (!Connected)
        {
            await _lifetime.CancelAsync();
        }
        await _serve;
        _listener.Close();
        _lifetime.Dispose();
    }

    private async Task ServeAsync()
    {
        HttpListenerContext context;
        try
        {
            context = await _listener.GetContextAsync().WaitAsync(_lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Connected = true;
        using WebSocket socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
        byte[] buffer = new byte[CdpDefaults.ReceiveBufferBytes];
        while (true)
        {
            WebSocketReceiveResult frame;
            try
            {
                frame = await socket.ReceiveAsync(buffer, _lifetime.Token);
            }
            catch (WebSocketException)
            {
                // The client aborted: what it sent is what was received.
                return;
            }
            if (frame.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, _lifetime.Token);
                return;
            }

            using JsonDocument command = JsonDocument.Parse(buffer.AsMemory(0, frame.Count));
            string described = Describe(command.RootElement);
            _received.Add(described);
            _onCommand?.Invoke(described);
            if (_replies?.Invoke(described) == false)
            {
                continue;
            }
            long id = command.RootElement.GetProperty("id").GetInt64();
            byte[] reply = JsonSerializer.SerializeToUtf8Bytes(
                new { id, result = new { result = new { type = "boolean", value = true } } });
            try
            {
                await socket.SendAsync(reply, WebSocketMessageType.Text, endOfMessage: true, _lifetime.Token);
            }
            catch (WebSocketException)
            {
                return;
            }
        }
    }

    private static string Describe(JsonElement command)
    {
        string method = command.GetProperty("method").GetString()!;
        JsonElement parameters = command.GetProperty("params");
        if (parameters.TryGetProperty("type", out JsonElement type))
        {
            string text = parameters.TryGetProperty("text", out JsonElement typed) ? typed.GetString()! : string.Empty;
            return $"{method} {type.GetString()} {text}";
        }
        return parameters.TryGetProperty("text", out JsonElement inserted)
            ? $"{method} {inserted.GetString()}"
            : method;
    }
}
