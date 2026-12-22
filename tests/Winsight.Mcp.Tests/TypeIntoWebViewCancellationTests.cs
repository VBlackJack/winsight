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

using System.Runtime.Versioning;
using FluentAssertions;
using Winsight.Core.Modules.Processes;
using Winsight.Core.Modules.WebView2;
using Winsight.Core.Tests;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>The tool hands the client's token on: a fake process table stands in for a WebView2 host.</summary>
[SupportedOSPlatform("windows")]
public sealed class TypeIntoWebViewCancellationTests
{
    private const int WebViewProcessId = int.MaxValue - 3;

    [Fact]
    public async Task A_cancellation_while_typing_stops_the_tool()
    {
        UnlockedSession.Require();
        using CancellationTokenSource caller = new();
        await using FakeCdpEndpoint endpoint = FakeCdpEndpoint.Start(_ => caller.Cancel());

        Func<Task> act = () => TypeAsync(endpoint.Port, caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await endpoint.ReceivedAsync()).Should().HaveCount(2, "the first key is released and nothing else is typed");
    }

    [Fact]
    public async Task A_call_already_cancelled_does_not_connect()
    {
        UnlockedSession.Require();
        using CancellationTokenSource caller = new();
        await caller.CancelAsync();
        await using FakeCdpEndpoint endpoint = FakeCdpEndpoint.Start();

        Func<Task> act = () => TypeAsync(endpoint.Port, caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        endpoint.Connected.Should().BeFalse();
    }

    private static Task<string> TypeAsync(int port, CancellationToken cancellationToken)
    {
        WebView2Detector detector = new(
            (out IReadOnlyList<ProcessTableEntry> entries, out int error) =>
            {
                entries = [new(WebViewProcessId, Environment.ProcessId, "msedgewebview2.exe")];
                error = 0;
                return true;
            },
            _ => $"webview --remote-debugging-port={port}",
            () => new Dictionary<int, HashSet<int>> { [port] = [WebViewProcessId] });
        return TypeIntoWebViewTool.TypeIntoWebView(
            detector,
            new SessionTarget(),
            port,
            targetId: "page",
            text: "abc",
            hostProcessId: Environment.ProcessId,
            cancellationToken: cancellationToken);
    }
}
