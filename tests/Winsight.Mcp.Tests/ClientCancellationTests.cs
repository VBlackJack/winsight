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

using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.VisualRegression;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class ClientCancellationTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData("run_steps")]
    [InlineData("replay_steps")]
    [InlineData("wait_for_element")]
    [InlineData("wait_for_visual_change")]
    [InlineData("wait_for_visual_stable")]
    [InlineData("click_and_wait")]
    [InlineData("type_into_webview")]
    public async Task The_cancellation_token_stays_out_of_the_schema(string tool)
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        tools.Single(t => t.Name == tool).ProtocolTool.InputSchema.GetRawText()
            .Should().NotContain("cancellationToken");
    }

    [Fact]
    public async Task A_client_that_gives_up_stops_the_batch_before_its_next_step()
    {
        BlockingWaits waits = new();
        await using InMemoryServer server = await InMemoryServer.StartAsync(services => services.AddSingleton(
            new StepRunner(
                new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), new WindowCapture(),
                NativeForegroundReader.Instance, waits)));
        const string Wait =
            """{ "action": "wait", "processId": 4, "automationId": "X", "condition": "exists" }""";
        using JsonDocument steps = JsonDocument.Parse($"[{Wait},{Wait}]");
        using CancellationTokenSource client = new();

        RequestId id = new("abandoned-call");
        Task<JsonRpcResponse> call = server.Client.SendRequestAsync(
            new JsonRpcRequest
            {
                Id = id,
                Method = RequestMethods.ToolsCall,
                Params = JsonNode.Parse(
                    $$"""{ "name": "run_steps", "arguments": { "steps": {{steps.RootElement.GetRawText()}} } }"""),
            },
            client.Token);
        await waits.Started.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);

        // What a client that stops waiting sends.
        await server.Client.SendNotificationAsync(
            NotificationMethods.CancelledNotification,
            new CancelledNotificationParams { RequestId = id },
            cancellationToken: TestContext.Current.CancellationToken);

        await waits.Cancelled.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        await client.CancelAsync();
        await FluentActions.Awaiting(() => call).Should().ThrowAsync<OperationCanceledException>();
        waits.Calls.Should().Be(1);
    }

    /// <summary>A wait that lasts until the request is cancelled.</summary>
    private sealed class BlockingWaits : IStepWaits
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Calls { get; private set; }

        public OperationResult Element(
            int processId,
            BatchStep step,
            ElementLocator locator,
            WaitCondition condition,
            int? maxWaitMs,
            CancellationToken cancellationToken)
        {
            Calls++;
            Started.TrySetResult();
            if (cancellationToken.WaitHandle.WaitOne(Patience))
            {
                Cancelled.TrySetResult();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return OperationResult.Failure("never cancelled");
        }

        public OperationResult VisualChange(
            int processId, BatchStep step, VisualWaitOptions options, Bitmap? reference,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public OperationResult VisualStable(
            int processId, BatchStep step, VisualWaitOptions options,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public OperationResult Hover(
            int processId, BatchStep step, ElementLocator locator, int? maxWaitMs,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Bitmap CaptureReference(int processId, BatchStep wait) => throw new NotSupportedException();

        public OperationResult HoverPoint(int processId, BatchStep step, bool windowRelative, WindowIdentity? expectedWindow) =>
            throw new NotSupportedException();
    }
}
