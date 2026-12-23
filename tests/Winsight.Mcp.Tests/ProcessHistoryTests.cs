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
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>The history of a process ends with the process, and only a few are kept.</summary>
public sealed class ProcessHistoryTests
{
    private const int ProcessId = 4321;
    private const string Text = "hunter2-secret";

    private long? _start = 1;

    private SessionMemory Memory() => new() { ReadProcessStart = _ => _start };

    [Fact]
    public void A_process_that_reuses_the_id_starts_afresh()
    {
        SessionMemory memory = Memory();
        memory.RememberTypedText(ProcessId, Text);
        memory.RecordVerifiedStep(ProcessId, Step());
        memory.NextVerifiedStepOrdinal(ProcessId);
        memory.SkipVerifiedStep(ProcessId, new SkippedStep(0, "reason"));

        _start = 2;

        memory.GetVerifiedSteps(ProcessId).Should().BeEmpty();
        memory.GetTypedTexts(ProcessId).Should().BeEmpty();
        memory.GetSkippedSteps(ProcessId).Should().BeEmpty();
        memory.NextVerifiedStepOrdinal(ProcessId).Should().Be(1);
    }

    [Fact]
    public void A_start_time_that_cannot_be_read_keeps_the_history()
    {
        SessionMemory memory = Memory();
        memory.RememberTypedText(ProcessId, Text);

        _start = null;
        memory.RememberTypedText(ProcessId, "second");

        memory.GetTypedTexts(ProcessId).Should().Equal(Text, "second");
    }

    [Fact]
    public void The_process_used_least_recently_leaves_first()
    {
        SessionMemory memory = Memory();
        for (int pid = 1; pid <= SessionMemory.MaxProcesses; pid++)
        {
            memory.RememberTypedText(pid, Text);
        }
        memory.GetTypedTexts(1);

        memory.RememberTypedText(SessionMemory.MaxProcesses + 1, Text);

        memory.GetTypedTexts(1).Should().NotBeEmpty();
        memory.GetTypedTexts(2).Should().BeEmpty();
        memory.GetTypedTexts(3).Should().NotBeEmpty();
    }

    [Fact]
    public void Close_app_forgets_the_history_of_an_ended_process()
    {
        using GuardrailScope scope = new();
        scope.Set(ToolAccessPolicy.DryRunVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessIdsVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, null)
            .Set(ToolAccessPolicy.DeniedProcessNamesVariable, null);
        // No process has this id, so close_app answers that it is already gone.
        const int ended = int.MaxValue;
        SessionMemory memory = new();
        memory.RememberTypedText(ended, Text);

        JsonElement closed = GuardrailScope.Parse(LifecycleTool.CloseApp(
            new AppLauncher(new WindowDiscovery()), new SessionTarget(), processId: ended, memory: memory));

        closed.GetProperty("success").GetBoolean().Should().BeTrue(closed.ToString());
        memory.GetTypedTexts(ended).Should().BeEmpty();
    }

    private static ProfileStep Step() => new(
        new Winsight.Core.Models.ElementLocator(Name: "Save"), "activate",
        new Winsight.Core.Models.SceneExpectation("exists"));
}
