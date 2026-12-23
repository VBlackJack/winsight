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
using System.Runtime.Versioning;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.Ocr;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A picture that cannot be taken costs neither the other conditions, the scene, nor the journal.</summary>
[SupportedOSPlatform("windows")]
public sealed class UnansweredWindowToolTests : IDisposable
{
    private const long Handle = 0x42;
    private const int WaitMs = 1000;
    private const string Absent = "no window has this title";
    private static readonly WindowBounds Bounds = new(0, 0, 64, 48);

    private readonly GuardrailScope _scope = new();
    private int _probes;

    /// <summary>How many probes the window answers before it stops.</summary>
    private int _answers;

    public UnansweredWindowToolTests()
    {
        ToolAccessPolicy.IsOwnHost = _ => false;
        _scope.Set(ScreenshotOutput.OutputDirectoryVariable, AppContext.BaseDirectory);
    }

    public void Dispose() => _scope.Dispose();

    [Fact]
    public async Task Another_branch_wins_while_a_visual_change_cannot_be_captured()
    {
        _answers = 1;

        JsonElement result = await WaitAny(
            new WaitAnyBranch("visual_change"), new WaitAnyBranch("window_closed", WindowTitle: Absent));

        result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(1, result.ToString());
        _probes.Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task Another_branch_wins_while_the_text_of_a_window_cannot_be_read()
    {
        JsonElement result = await WaitAny(
            new WaitAnyBranch("ocr_contains", ExpectedText: "Saved"),
            new WaitAnyBranch("window_closed", WindowTitle: Absent));

        result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(1, result.ToString());
    }

    [Fact]
    public async Task A_visual_change_wait_without_a_first_picture_fails()
    {
        JsonElement result = await WaitAny(new WaitAnyBranch("visual_change"));

        result.GetProperty("success").GetBoolean().Should().BeFalse();
        result.ToString().Should().Contain("target_not_responding:");
    }

    [Fact]
    public void A_visual_change_that_cannot_be_captured_is_not_passed_so_that_polling_goes_on()
    {
        TruthHarness harness = new();
        SceneStore.Entry entry = harness.Observe();
        using CapturedFrame before = new(
            new Bitmap(4, 4), new WindowIdentity(Environment.ProcessId, Handle, Bounds),
            new WindowRegion(0, 0, 4, 4));

        (bool passed, object? evidence) = VerifiedSceneTool.Check(
            Services(), entry, new SceneExpectation("visual_change"), before);

        passed.Should().BeFalse();
        evidence.Should().BeOfType<string>().Which.Should().StartWith("target_not_responding:");
    }

    [Fact]
    public void The_hint_of_the_driver_is_kept_and_the_window_is_not_pictured()
    {
        SceneCapture unread = Scene() with { SurfaceHint = TargetNotRespondingException.SceneHint };

        SceneCapture enriched = VerifiedSceneTool.EnrichCapture(
            Services(), Environment.ProcessId, null, unread, includeOcr: true);

        enriched.SurfaceHint.Should().Be(TargetNotRespondingException.SceneHint);
        _probes.Should().Be(0);
    }

    [Fact]
    public void A_window_that_stops_answering_at_ocr_keeps_its_scene_and_says_so()
    {
        Assert.SkipWhen(VisualTextReader.AvailableLanguages().Count == 0, "No Windows OCR component.");

        SceneCapture enriched = VerifiedSceneTool.EnrichCapture(
            Services(), Environment.ProcessId, null, Scene(), includeOcr: true);

        enriched.Elements.Should().ContainSingle();
        enriched.SurfaceHint.Should().Be(TargetNotRespondingException.SceneHint);
    }

    [Fact]
    public void Act_and_observe_keeps_its_journal_when_the_last_picture_cannot_be_taken()
    {
        JsonElement data = ActAndObserve(includeScreenshot: true).GetProperty("data");

        data.TryGetProperty("screenshot", out _).Should().BeFalse();
        data.GetProperty("screenshotError").GetString().Should().StartWith("target_not_responding:");
        data.GetProperty("action").GetProperty("steps").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public void Act_and_observe_has_no_screenshot_error_field_when_nothing_failed()
    {
        JsonElement data = ActAndObserve(includeScreenshot: false).GetProperty("data");

        data.TryGetProperty("screenshotError", out _).Should().BeFalse();
    }

    private JsonElement ActAndObserve(bool includeScreenshot) =>
        GuardrailScope.Parse(AgentExperienceTool.ActAndObserve(
            new ScriptedWaits().Runner(), new UiSnapshotter(new WindowDiscovery(), new AffordanceScanner()),
            new AffordanceScanner(), Capture(), new SessionTarget(), new SessionMemory(),
            new BatchStep("wait", AutomationId: "x", Condition: "exists"),
            includeScreenshot: includeScreenshot, processId: Environment.ProcessId));

    private async Task<JsonElement> WaitAny(params WaitAnyBranch[] conditions) =>
        GuardrailScope.Parse(await WaitAnyTool.WaitAny(
            new SceneStore(Services()), new SessionTarget(), conditions, timeoutMs: WaitMs,
            processId: Environment.ProcessId, cancellationToken: TestContext.Current.CancellationToken));

    private WindowCapture Capture() => new(
        (_, _) => ++_probes <= _answers,
        (Graphics _, IntPtr _, out int win32Error) =>
        {
            win32Error = 0;
            return true;
        },
        _ => Bounds,
        (_, _) => new IntPtr(Handle));

    private SceneServices Services()
    {
        SceneServices baseline = SceneServices.Default;
        WindowCapture capture = Capture();
        return new SceneServices(
            baseline.Driver, baseline.Windows, baseline.ManagedState, baseline.ElementState,
            baseline.WebView2, capture, baseline.Invoker, baseline.VisualDiffer, new VisualTextReader(capture),
            baseline.Profiles, new SessionMemory());
    }

    private static SceneCapture Scene() => new(
        [new WindowDescriptor(Environment.ProcessId, Handle, "App", "app", true, 0, 0, 64, 48)],
        [TruthDriver.Element("e1", "Button", "Save")], false, "uia");
}
