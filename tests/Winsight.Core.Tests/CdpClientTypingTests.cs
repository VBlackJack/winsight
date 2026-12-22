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
using FluentAssertions;
using Winsight.Core.Modules.Cdp;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>The client against a scripted endpoint on the loopback: what is sent, and in which order.</summary>
public sealed class CdpClientTypingTests
{
    // U+1F600, outside the basic plane.
    private const string Emoji = "\ud83d\ude00";

    [Fact]
    public async Task A_surrogate_pair_is_inserted_between_the_key_events_around_it()
    {
        await using FakeEndpoint endpoint = FakeEndpoint.Start();
        int sent;
        await using (CdpClient client = await endpoint.ConnectAsync())
        {
            sent = await client.TypeTextAsync("a" + Emoji + "b", "#field", TestContext.Current.CancellationToken);
        }

        sent.Should().Be(5);
        (await endpoint.ReceivedAsync()).Should().Equal(
            "Runtime.evaluate",
            "Input.dispatchKeyEvent keyDown a",
            "Input.dispatchKeyEvent keyUp ",
            "Input.insertText " + Emoji,
            "Input.dispatchKeyEvent keyDown b",
            "Input.dispatchKeyEvent keyUp ");
    }

    [Fact]
    public async Task A_refused_text_touches_nothing_not_even_the_focus()
    {
        await using FakeEndpoint endpoint = FakeEndpoint.Start();
        await using (CdpClient client = await endpoint.ConnectAsync())
        {
            Func<Task> act = () => client.TypeTextAsync("ab\ud83d", "#field", TestContext.Current.CancellationToken);

            await act.Should().ThrowAsync<ArgumentException>();
        }

        (await endpoint.ReceivedAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\t")]
    public async Task A_lone_enter_or_tab_is_typed(string text)
    {
        await using FakeEndpoint endpoint = FakeEndpoint.Start();
        await using CdpClient client = await endpoint.ConnectAsync();

        int sent = await client.TypeTextAsync(text, cancellationToken: TestContext.Current.CancellationToken);

        sent.Should().Be(2);
    }

    private sealed class FakeEndpoint : IAsyncDisposable
    {
        private static readonly TimeSpan Budget = TimeSpan.FromSeconds(20);

        private readonly HttpListener _listener;
        private readonly int _port;
        private readonly CancellationTokenSource _lifetime = new(Budget);
        private readonly List<string> _received = [];
        private readonly Task _serve;

        private FakeEndpoint(HttpListener listener, int port)
        {
            _listener = listener;
            _port = port;
            _serve = ServeAsync();
        }

        public static FakeEndpoint Start()
        {
            TcpListener probe = new(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            HttpListener listener = new();
            listener.Prefixes.Add($"http://{CdpDefaults.Host}:{port}/");
            listener.Start();
            return new FakeEndpoint(listener, port);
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
            await _serve;
            _listener.Close();
            _lifetime.Dispose();
        }

        private async Task ServeAsync()
        {
            HttpListenerContext context = await _listener.GetContextAsync().WaitAsync(_lifetime.Token);
            using WebSocket socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
            byte[] buffer = new byte[CdpDefaults.ReceiveBufferBytes];
            while (true)
            {
                WebSocketReceiveResult frame = await socket.ReceiveAsync(buffer, _lifetime.Token);
                if (frame.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, _lifetime.Token);
                    return;
                }

                using JsonDocument command = JsonDocument.Parse(buffer.AsMemory(0, frame.Count));
                _received.Add(Describe(command.RootElement));
                long id = command.RootElement.GetProperty("id").GetInt64();
                byte[] reply = JsonSerializer.SerializeToUtf8Bytes(
                    new { id, result = new { result = new { type = "boolean", value = true } } });
                await socket.SendAsync(reply, WebSocketMessageType.Text, endOfMessage: true, _lifetime.Token);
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
}
