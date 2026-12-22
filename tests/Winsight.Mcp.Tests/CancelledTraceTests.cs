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

public sealed class CancelledTraceTests
{
    private const string ToolName = "Probe";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancelled_call_leaves_one_line_marked_cancelled(bool asynchronous)
    {
        using TraceDirectory traces = new();
        using CancellationTokenSource cancel = new();
        await cancel.CancelAsync();
        CancellationToken token = cancel.Token;

        Func<Task> call = asynchronous
            ? () => ToolSafety.SafeInvokeAsync(
                () => Task.FromCanceled<string>(token), ToolName, token)
            : () =>
            {
                ToolSafety.SafeInvoke(() => throw new OperationCanceledException(token), ToolName, token);
                return Task.CompletedTask;
            };

        await call.Should().ThrowAsync<OperationCanceledException>();
        using JsonDocument line = JsonDocument.Parse(Lines(traces).Single());
        line.RootElement.GetProperty("toolName").GetString().Should().Be(ToolName);
        line.RootElement.GetProperty("cancelled").GetBoolean().Should().BeTrue();
        line.RootElement.GetProperty("isError").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void A_line_for_a_call_that_ended_has_no_cancelled_member()
    {
        using TraceDirectory traces = new();

        ToolSafety.SafeInvoke(() => "{}", ToolName, TestContext.Current.CancellationToken);
        ToolSafety.SafeInvoke(() => throw new InvalidOperationException(), ToolName, TestContext.Current.CancellationToken);

        Lines(traces).Should().HaveCount(2).And.NotContain(text => text.Contains("cancelled"));
    }

    private static string[] Lines(TraceDirectory traces) =>
        Directory.GetFiles(traces.Path, "*.jsonl").SelectMany(File.ReadAllLines).ToArray();
}
