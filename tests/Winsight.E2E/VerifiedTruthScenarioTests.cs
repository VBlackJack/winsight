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

using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.E2E;

/// <summary>The verified tools against real windows and a real process exit.</summary>
[Trait("Category", "E2E")]
public sealed class VerifiedTruthScenarioTests
{
    private const string SampleTitle = "Winsight Sample - Counter";
    private const string NeverOpenedTitle = "Winsight Sample - never opened";
    private const string ManyButtonsTitle = "Winsight Lab - Many buttons";
    private const int PageSize = 200;
    private const int ExitTimeoutMs = 5000;

    // Whether the process has ended when the answer is built depends on the machine, so
    // this test makes no claim on the evidence.
    [Fact]
    public async Task Closing_the_main_window_is_verified()
    {
        using Process process = StartSample();
        try
        {
            SceneStore store = new();
            SceneStore.Entry scene = Observe(store, process.Id);
            SceneElement close = scene.Capture.Elements.Single(n => n.Locator.AutomationId == "Close");

            JsonElement result = await Act(store, new SceneAction(scene.Id, close.Ref, "activate",
                new SceneExpectation("window_closed", WindowTitle: SampleTitle), TimeoutMs: ExitTimeoutMs));

            result.GetProperty("status").GetString().Should().Be("verified", result.ToString());
        }
        finally { Stop(process); }
    }

    [Fact]
    public async Task The_exit_code_of_a_process_opened_by_id_is_read_after_it_ends()
    {
        using Process started = StartSample();
        try
        {
            SceneStore store = new();
            SceneStore.Entry scene = Observe(store, started.Id);
            SceneElement close = scene.Capture.Elements.Single(n => n.Locator.AutomationId == "Close");

            // A condition that never holds keeps the server waiting until the process has really
            // ended, so the answer carries the exit code it could read through its own handle.
            JsonElement result = await Act(store, new SceneAction(scene.Id, close.Ref, "activate",
                new SceneExpectation("window_open", WindowTitle: NeverOpenedTitle), TimeoutMs: ExitTimeoutMs));

            result.GetProperty("status").GetString().Should().Be("dispatched_unconfirmed", result.ToString());
            JsonElement evidence = result.GetProperty("evidence");
            evidence.GetProperty("processExited").GetBoolean().Should().BeTrue(result.ToString());
            evidence.GetProperty("exitCode").GetInt32().Should().Be(0, result.ToString());
        }
        finally { Stop(started); }
    }

    [Fact]
    public async Task A_toggle_without_a_locator_reads_the_acted_element()
    {
        using Process process = StartSample();
        try
        {
            SceneStore store = new();
            SceneStore.Entry scene = Observe(store, process.Id);
            SceneElement toggle = scene.Capture.Elements.Single(n => n.Locator.AutomationId == "FeatureToggle");

            JsonElement result = await Act(store, new SceneAction(
                scene.Id, toggle.Ref, "activate", new SceneExpectation("toggle", "on")));

            result.GetProperty("status").GetString().Should().Be("verified", result.ToString());
        }
        finally { Stop(process); }
    }

    [Fact]
    public async Task A_batch_step_acts_on_a_target_beyond_the_first_page()
    {
        using WpfLabSession lab = WpfLabSession.Start("--many-buttons");
        ElementLocator readout = new(AutomationId: "ManyButtonsPressed");
        new ElementWaiter().Wait(lab.ProcessId, readout, WaitCondition.Exists, windowTitle: ManyButtonsTitle,
            cancellationToken: TestContext.Current.CancellationToken).Success.Should().BeTrue();
        SceneStore store = new();
        ElementLocator last = new(AutomationId: "ManyButton250");
        SceneCapture page = new UiaSceneDriver().Capture(lab.ProcessId, ManyButtonsTitle, PageSize);
        page.Truncated.Should().BeTrue("the target must lie beyond one page");
        page.Elements.Should().NotContain(e => e.Locator.AutomationId == last.AutomationId);
        VerifiedBatchStep[] steps = [new(last, "activate",
            new SceneExpectation("name", "Pressed: 250", readout, ManyButtonsTitle), WindowTitle: ManyButtonsTitle)];

        using JsonDocument result = JsonDocument.Parse(await VerifiedBatchTool.RunVerifiedSteps(
            store, new SessionTarget(), steps, lab.ProcessId, cancellationToken: TestContext.Current.CancellationToken));

        result.RootElement.GetProperty("verified").GetBoolean().Should().BeTrue(result.RootElement.ToString());
    }

    private static Process StartSample()
    {
        Process process = Process.Start(new ProcessStartInfo(SampleAppLocator.ResolveExecutablePath()) { UseShellExecute = false })!;
        new ElementWaiter().Wait(process.Id, new ElementLocator(AutomationId: "CountLabel"), WaitCondition.Exists,
            cancellationToken: TestContext.Current.CancellationToken).Success.Should().BeTrue();
        return process;
    }

    private static SceneStore.Entry Observe(SceneStore store, int processId)
    {
        using JsonDocument observed = JsonDocument.Parse(
            VerifiedSceneTool.Observe(store, new SessionTarget(), processId, SampleTitle));
        return store.Get(observed.RootElement.GetProperty("data").GetProperty("id").GetString()!)!;
    }

    private static async Task<JsonElement> Act(SceneStore store, SceneAction request)
    {
        using JsonDocument result = JsonDocument.Parse(
            await VerifiedSceneTool.Act(store, request, TestContext.Current.CancellationToken));
        return result.RootElement.Clone();
    }

    private static void Stop(Process process)
    {
        if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
    }
}
