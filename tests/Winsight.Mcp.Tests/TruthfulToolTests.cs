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

using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class TruthfulToolTests
{
    private const int SystemProcessId = 4;

    [Theory]
    [InlineData("child_count", null)]
    [InlineData("value_equals", null)]
    public void Click_and_wait_validates_the_wait_before_clicking(string condition, int? expectedCount)
    {
        // The System process owns no window, so even a click that got through sends nothing.
        string json = AgentExperienceTool.ClickAndWait(
            new ActionInvoker(), new ElementWaiter(), new UiSnapshotter(new WindowDiscovery(), new AffordanceScanner()),
            new SessionTarget(), automationId: "X", condition: condition, expectedCount: expectedCount,
            processId: SystemProcessId, cancellationToken: TestContext.Current.CancellationToken);

        using JsonDocument document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("error").GetString().Should()
            .Contain("expected").And.NotContain("click_and_wait failed");
    }

    [Fact]
    public void Replay_replaces_only_the_recorded_default_process()
    {
        BatchReplay replay = Replay(10, 10, 20);

        RunStepsTool.TryRemapSteps(replay, 99, out IReadOnlyList<BatchStep> steps, out _).Should().BeTrue();

        steps.Select(s => s.ProcessId ?? 99).Should().Equal(99, 20);
    }

    [Fact]
    public void Replay_without_a_recorded_default_refuses_several_processes()
    {
        BatchReplay replay = Replay(null, 10, 20);

        RunStepsTool.TryRemapSteps(replay, 99, out _, out OperationResult refusal).Should().BeFalse();

        refusal.Error.Should().StartWith("replay_target_ambiguous: ").And.Contain("10").And.Contain("20");
    }

    [Fact]
    public void Include_titles_still_withholds_processes_outside_the_allow_list()
    {
        using AllowOnlyThisProcess allow = new();

        string json = ListWindowsTool.Render(
            [Window(Environment.ProcessId, "mine"), Window(SystemProcessId, "secret")],
            targetProcessId: null, processId: null, includeTitles: true);

        json.Should().Contain("mine").And.NotContain("secret");
    }

    [Fact]
    public void User_activity_reveals_no_title_for_a_process_outside_the_allow_list()
    {
        using AllowOnlyThisProcess allow = new();

        UserActivityTool.RevealTitleFor(SystemProcessId, new SessionTarget()).Should().BeEmpty();
        UserActivityTool.RevealTitleFor(Environment.ProcessId, new SessionTarget())
            .Should().Equal(Environment.ProcessId);
    }

    [Fact]
    public void Describe_ui_reports_that_its_list_is_truncated()
    {
        string json = DescribeUiTool.Render([], truncated: true, truncationReason: "max_results");

        using JsonDocument document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("truncated").GetBoolean().Should().BeTrue();
        document.RootElement.GetProperty("truncationReason").GetString().Should().Be("max_results");
    }

    private static BatchReplay Replay(int? defaultProcessId, params int[] stepProcessIds) =>
        new(
            DateTime.UtcNow,
            stepProcessIds.Select(pid => new BatchStep("click", ProcessId: pid, Name: "x")).ToList(),
            defaultProcessId,
            StopOnError: true,
            MaxDurationMs: null,
            new BatchResult(true, 0, 0, null, []));

    private static WindowDescriptor Window(int processId, string title) =>
        new(processId, 1, title, "app", false, 0, 0, 1, 1, "main", "cls", 0, false);

    private sealed class AllowOnlyThisProcess : IDisposable
    {
        private readonly string? _before =
            Environment.GetEnvironmentVariable(ToolAccessPolicy.AllowedProcessIdsVariable);

        public AllowOnlyThisProcess() => Environment.SetEnvironmentVariable(
            ToolAccessPolicy.AllowedProcessIdsVariable, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        public void Dispose() =>
            Environment.SetEnvironmentVariable(ToolAccessPolicy.AllowedProcessIdsVariable, _before);
    }
}
