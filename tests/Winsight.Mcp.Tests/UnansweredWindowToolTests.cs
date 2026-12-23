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
using Windows.Media.Ocr;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A picture that cannot be taken costs neither the other conditions, the scene, nor the journal.</summary>
[SupportedOSPlatform("windows10.0.10240.0")]
public sealed class UnansweredWindowToolTests : IDisposable
{
    private const long Handle = 0x42;
    private const int WaitMs = 1000;
    // Clearly past the limit: a sleep and the stopwatch of the wait do not count alike.
    private const int PastLimitMs = WaitMs + 200;
    private const string Absent = "no window has this title";
    private static readonly WindowBounds Bounds = new(0, 0, 64, 48);

    private readonly GuardrailScope _scope = new();
    private int _probes;

    /// <summary>How many probes the window leaves unanswered before it answers again.</summary>
    private int _silentFirst;

    /// <summary>How many prints were made; every one after the first is white, unlike it.</summary>
    private int _prints;

    /// <summary>How many probes the window answers before it stops.</summary>
    private int _answers;

    /// <summary>Called on each probe.</summary>
    private Action _onProbe = () => { };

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
        SkipWithoutOcr();

        JsonElement result = await WaitAny(
            new WaitAnyBranch("ocr_contains", ExpectedText: "Saved"),
            new WaitAnyBranch("window_closed", WindowTitle: Absent));

        result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(1, result.ToString());
        _probes.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task A_window_that_did_not_answer_is_asked_once_per_pass()
    {
        const int Baselines = 3;
        _answers = Baselines;

        JsonElement result = await WaitAny(
            new WaitAnyBranch("visual_change"), new WaitAnyBranch("visual_change"),
            new WaitAnyBranch("visual_change"), new WaitAnyBranch("window_closed", WindowTitle: Absent));

        result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(3, result.ToString());
        _probes.Should().Be(Baselines + 1);
    }

    [Fact]
    public async Task Each_window_filter_that_did_not_answer_is_asked_in_its_own_right()
    {
        const int Baselines = 2;
        _answers = Baselines;

        await WaitAny(
            new WaitAnyBranch("visual_change", WindowTitle: "first"),
            new WaitAnyBranch("visual_change", WindowTitle: "second"),
            new WaitAnyBranch("window_closed", WindowTitle: Absent));

        _probes.Should().Be(Baselines * 2);
    }

    [Fact]
    public async Task A_cancelled_wait_asks_no_further_branch()
    {
        const int Baselines = 2;
        _answers = Baselines;
        using CancellationTokenSource cancellation = new();
        _onProbe = () =>
        {
            if (_probes > Baselines) cancellation.Cancel();
        };

        Func<Task> wait = () => WaitAnyTool.WaitAny(
            new SceneStore(Services()), new SessionTarget(),
            [
                new WaitAnyBranch("visual_change", WindowTitle: "first"),
                new WaitAnyBranch("visual_change", WindowTitle: "second"),
            ],
            timeoutMs: WaitMs, processId: Environment.ProcessId, cancellationToken: cancellation.Token);

        await wait.Should().ThrowAsync<OperationCanceledException>();
        _probes.Should().Be(Baselines + 1);
    }

    [Fact]
    public async Task A_visual_change_wait_that_never_got_a_picture_times_out_and_says_why()
    {
        JsonElement result = await WaitAny(new WaitAnyBranch("visual_change"));

        result.GetProperty("error").GetString().Should()
            .StartWith("timed_out:").And.Contain("target_not_responding:");
    }

    [Fact]
    public async Task Another_branch_wins_while_a_visual_change_has_no_first_picture()
    {
        JsonElement result = await WaitAny(
            new WaitAnyBranch("visual_change"), new WaitAnyBranch("window_closed", WindowTitle: Absent));

        result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(1, result.ToString());
    }

    [Fact]
    public async Task A_first_picture_taken_late_is_what_later_passes_compare_with()
    {
        _silentFirst = 2;
        _answers = int.MaxValue;

        JsonElement result = await WaitAny(new WaitAnyBranch("visual_change"));

        result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(0, result.ToString());
        _prints.Should().Be(2);
    }

    [Fact]
    public async Task The_time_of_the_first_picture_counts_in_the_wait()
    {
        const int SlowMs = 300;
        const int TimerSlackMs = 50;
        _answers = int.MaxValue;
        _onProbe = () =>
        {
            if (_probes == 1) Thread.Sleep(SlowMs);
        };

        JsonElement result = await WaitAny(
            new WaitAnyBranch("visual_change"), new WaitAnyBranch("window_closed", WindowTitle: Absent));

        result.GetProperty("data").GetProperty("elapsedMs").GetInt64()
            .Should().BeGreaterThanOrEqualTo(SlowMs - TimerSlackMs);
    }

    [Fact]
    public async Task No_further_first_picture_is_taken_once_a_silence_has_used_up_the_time()
    {
        _onProbe = () => Thread.Sleep(PastLimitMs);

        await WaitAny(
            new WaitAnyBranch("visual_change", WindowTitle: "first"),
            new WaitAnyBranch("visual_change", WindowTitle: "second"));

        _probes.Should().Be(1);
    }

    [Fact]
    public async Task A_capped_wait_says_that_a_window_did_not_answer()
    {
        _scope.Set(CallCapPolicy.MaxCallVariable, "1000");

        JsonElement result = GuardrailScope.Parse(await WaitAnyTool.WaitAny(
            new SceneStore(Services()), new SessionTarget(), [new WaitAnyBranch("visual_change")],
            timeoutMs: WaitMs * 3, processId: Environment.ProcessId,
            cancellationToken: TestContext.Current.CancellationToken));

        result.GetProperty("error").GetString().Should()
            .StartWith(CallCapPolicy.CappedCode).And.Contain("target_not_responding:");
    }

    [Theory]
    [InlineData("window_closed")]
    [InlineData("window_open")]
    public async Task Past_the_time_limit_a_window_branch_is_still_evaluated(string kind)
    {
        JsonElement result = await WaitAnyWith(
            (_, _, _) =>
            {
                Thread.Sleep(PastLimitMs);
                return SilentProbe();
            },
            ElementBranch("element_exists"), new WaitAnyBranch(kind, WindowTitle: Absent));

        if (kind == "window_closed")
        {
            result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(1, result.ToString());
        }
        else
        {
            result.GetProperty("error").GetString().Should()
                .StartWith("timed_out:").And.NotContain("never evaluated");
        }
    }

    [Fact]
    public async Task A_timeout_names_the_branches_that_were_never_evaluated()
    {
        JsonElement result = await WaitAnyWith(
            (_, _, _) =>
            {
                Thread.Sleep(PastLimitMs);
                return SilentProbe();
            },
            ElementBranch("element_exists", "first"), ElementBranch("element_exists", "first"));

        result.GetProperty("error").GetString().Should().Contain("Branch(es) 1 were never evaluated.");
    }

    [Fact]
    public async Task A_timeout_says_that_a_window_could_not_be_captured()
    {
        _answers = 1;

        JsonElement result = await WaitAny(new WaitAnyBranch("visual_change"));

        result.GetProperty("error").GetString().Should()
            .StartWith("timed_out:").And.Contain("target_not_responding:");
    }

    [Fact]
    public async Task A_timeout_says_that_the_text_of_a_window_could_not_be_read()
    {
        SkipWithoutOcr();

        JsonElement result = await WaitAny(new WaitAnyBranch("ocr_contains", ExpectedText: "Saved"));

        result.GetProperty("error").GetString().Should()
            .StartWith("timed_out:").And.Contain("target_not_responding:");
    }

    [Theory]
    [InlineData("element_exists")]
    [InlineData("element_not_exists")]
    [InlineData("value_contains")]
    public async Task A_timeout_says_that_an_element_could_not_be_read(string kind)
    {
        JsonElement result = await WaitAnyWith((_, _, _) => SilentProbe(), ElementBranch(kind));

        result.GetProperty("error").GetString().Should()
            .StartWith("timed_out:").And.Contain("target_not_responding:");
    }

    [Fact]
    public async Task Past_the_time_limit_a_silent_window_ends_the_pass()
    {
        List<string?> asked = new();

        await WaitAnyWith(
            (_, _, windowTitle) =>
            {
                asked.Add(windowTitle);
                Thread.Sleep(PastLimitMs);
                return SilentProbe();
            },
            ElementBranch("element_exists", "first"), ElementBranch("element_exists", "first"));

        asked.Should().Equal("first");
    }

    [Fact]
    public async Task A_branch_on_another_window_wins_although_a_first_picture_silence_used_up_the_time()
    {
        _onProbe = () => Thread.Sleep(PastLimitMs);

        JsonElement result = await WaitAnyWith(
            (_, _, _) => FoundProbe(),
            new WaitAnyBranch("visual_change"), ElementBranch("element_exists", "other"));

        result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(1, result.ToString());
    }

    [Fact]
    public async Task A_branch_on_another_window_wins_although_an_element_silence_used_up_the_time()
    {
        JsonElement result = await WaitAnyWith(
            (_, _, windowTitle) =>
            {
                if (windowTitle != "first") return FoundProbe();
                Thread.Sleep(PastLimitMs);
                return SilentProbe();
            },
            ElementBranch("element_exists", "first"), ElementBranch("element_exists", "second"));

        result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(1, result.ToString());
    }

    [Fact]
    public async Task Past_the_time_limit_a_later_pass_ends_at_the_silence_for_every_window()
    {
        int silences = 0;
        int others = 0;

        await WaitAnyWith(
            (_, _, windowTitle) =>
            {
                if (windowTitle != "first")
                {
                    others++;
                    return new ElementProbe(
                        OperationResult.Failure("Element not found."), ElementLookupStatus.None, Complete: true);
                }
                if (++silences == 2) Thread.Sleep(PastLimitMs);
                return SilentProbe();
            },
            ElementBranch("element_exists", "first"), ElementBranch("element_exists", "second"));

        others.Should().Be(1);
    }

    [Fact]
    public async Task Past_the_time_limit_a_window_silent_at_the_first_picture_is_not_asked_for_an_element()
    {
        _onProbe = () => Thread.Sleep(PastLimitMs);
        int asked = 0;

        await WaitAnyWith(
            (_, _, _) =>
            {
                asked++;
                return FoundProbe();
            },
            new WaitAnyBranch("visual_change"), ElementBranch("element_exists"));

        asked.Should().Be(0);
    }

    [Fact]
    public async Task A_slow_pass_without_a_silence_still_evaluates_every_branch()
    {
        JsonElement result = await WaitAnyWith(
            (_, _, windowTitle) =>
            {
                if (windowTitle == "first") Thread.Sleep(WaitMs);
                return new ElementProbe(
                    windowTitle == "first" ? OperationResult.Failure("Element not found.") : OperationResult.Ok(),
                    ElementLookupStatus.Found, Complete: true);
            },
            ElementBranch("element_exists", "first"), ElementBranch("element_exists", "second"));

        result.GetProperty("data").GetProperty("matchedIndex").GetInt32().Should().Be(1, result.ToString());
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
    public void The_hint_of_the_driver_is_kept_and_the_text_is_still_asked_for()
    {
        SkipWithoutOcr();
        SceneCapture unread = Scene() with { SurfaceHint = TargetNotRespondingException.SceneHint };

        SceneCapture enriched = VerifiedSceneTool.EnrichCapture(
            Services(), Environment.ProcessId, null, unread, includeOcr: true);

        enriched.SurfaceHint.Should().Be(TargetNotRespondingException.SceneHint);
        _probes.Should().Be(1);
    }

    [Fact]
    public void A_text_that_could_be_read_beside_a_silent_window_is_not_marked_unread()
    {
        SkipWithoutOcr();
        _answers = int.MaxValue;
        SceneCapture beside = Scene() with { SurfaceHint = TargetNotRespondingException.SceneHint };

        SceneCapture enriched = VerifiedSceneTool.EnrichCapture(
            Services(), Environment.ProcessId, null, beside, includeOcr: true);

        enriched.Gaps.Should().NotHaveFlag(SceneGaps.Stopped);
    }

    [Fact]
    public void Another_hint_of_the_driver_is_not_replaced_by_a_refused_text()
    {
        SkipWithoutOcr();
        SceneCapture hinted = Scene() with { SurfaceHint = "driver_hint" };

        SceneCapture enriched = VerifiedSceneTool.EnrichCapture(
            Services(), Environment.ProcessId, null, hinted, includeOcr: true);

        enriched.SurfaceHint.Should().Be("driver_hint");
    }

    [Fact]
    public void A_first_diff_of_a_partly_read_window_says_that_it_was_cut_and_why()
    {
        JsonElement data = GuardrailScope.Parse(PerceiveChangesTool.BaselineCaptured(
            new UiSnapshot([], [], Truncated: true, TruncationReason: TraversalTruncationReasons.ComError)))
            .GetProperty("data");

        data.GetProperty("truncated").GetBoolean().Should().BeTrue();
        data.GetProperty("truncationReason").GetString().Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void A_window_that_stops_answering_at_ocr_keeps_its_scene_and_says_so()
    {
        SkipWithoutOcr();

        SceneCapture enriched = VerifiedSceneTool.EnrichCapture(
            Services(), Environment.ProcessId, null, Scene(), includeOcr: true);

        enriched.Elements.Should().ContainSingle();
        enriched.SurfaceHint.Should().Be(TargetNotRespondingException.SceneHint);
    }

    [Fact]
    public void A_scene_whose_text_was_refused_shows_no_change_against_one_that_read_it()
    {
        SkipWithoutOcr();

        SceneCapture unread = VerifiedSceneTool.EnrichCapture(
            Services(), Environment.ProcessId, null, Scene(), includeOcr: true);

        ShouldProveNothingAgainstReadText(unread);
    }

    [Fact]
    public void A_scene_whose_text_was_not_asked_of_a_silent_window_shows_no_change_either()
    {
        SceneCapture silent = Scene() with { SurfaceHint = TargetNotRespondingException.SceneHint };

        SceneCapture unread = VerifiedSceneTool.EnrichCapture(
            Services(), Environment.ProcessId, null, silent, includeOcr: true);

        ShouldProveNothingAgainstReadText(unread);
    }

    [Fact]
    public void The_loose_capture_of_an_unread_scene_is_incomplete_too()
    {
        SceneCapture silent = Scene() with { SurfaceHint = TargetNotRespondingException.SceneHint };

        SceneCapture loose = VerifiedSceneTool.EnrichCaptureWithBaseline(
            Services(), Environment.ProcessId, null, silent, actionableOnly: true, includeOcr: true).Loose;

        loose.Truncated.Should().BeTrue();
        loose.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
        loose.Gaps.Should().HaveFlag(SceneGaps.Stopped);
    }

    [Fact]
    public void An_acted_element_of_a_silent_window_is_not_reported_as_gone()
    {
        (bool passed, object? evidence) = CheckPinned(new SceneExpectation("value", Expected: "done"));

        passed.Should().BeFalse();
        JsonSerializer.SerializeToElement(evidence).GetProperty("code").GetString()
            .Should().Be("target_not_responding");
    }

    [Fact]
    public void An_element_found_in_a_window_that_then_falls_silent_still_exists()
    {
        (bool passed, object? evidence) = CheckPinned(
            new SceneExpectation("exists", Locator: new ElementLocator(Name: "Save")));

        passed.Should().BeTrue();
        JsonSerializer.SerializeToElement(evidence).GetProperty("count").GetInt32().Should().Be(1);
    }

    [Fact]
    public void Observe_says_why_it_has_no_screenshot()
    {
        JsonElement data = GuardrailScope.Parse(AgentExperienceTool.Observe(
            new WindowDiscovery(), new AffordanceScanner(), Capture(), new SessionTarget(), new SessionMemory(),
            includeScreenshot: true, processId: Environment.ProcessId)).GetProperty("data");

        data.TryGetProperty("screenshot", out _).Should().BeFalse();
        data.GetProperty("screenshotError").GetString().Should().StartWith("target_not_responding:");
    }

    [Fact]
    public void A_complete_scan_adds_no_truncation_field()
    {
        JsonElement data = GuardrailScope.Parse(AgentExperienceTool.PlanSteps(
            new AffordanceScanner(), new SessionTarget(), new SessionMemory(), "save",
            processId: Environment.ProcessId)).GetProperty("data");

        data.TryGetProperty("truncated", out _).Should().BeFalse();
        data.TryGetProperty("truncationReason", out _).Should().BeFalse();
    }

    [Fact]
    public void A_cut_scan_says_that_it_was_cut_and_why()
    {
        AgentExperienceTool.UiScan scan = AgentExperienceTool.UiScan.Of(
            [], truncated: true, TraversalTruncationReasons.ComError);

        scan.Truncated.Should().BeTrue();
        scan.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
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
        _answers = int.MaxValue;
        _scope.Set(ScreenshotOutput.OutputDirectoryVariable, _scope.Directory);

        JsonElement data = ActAndObserve(includeScreenshot: true).GetProperty("data");

        data.GetProperty("screenshot").GetProperty("path").GetString().Should().StartWith(_scope.Directory);
        data.TryGetProperty("screenshotError", out _).Should().BeFalse();
    }

    private static WaitAnyBranch ElementBranch(string kind, string? windowTitle = null) =>
        new(kind, Locator: new ElementLocator(Name: "Save"), WindowTitle: windowTitle, ExpectedText: "Saved");

    private static ElementProbe SilentProbe() => new(
        OperationResult.Failure(
            new TargetNotRespondingException(Handle, Environment.ProcessId, "its content cannot be read").Message),
        ElementLookupStatus.None, Complete: false);

    private static ElementProbe FoundProbe() =>
        new(OperationResult.Ok(), ElementLookupStatus.Found, Complete: true);

    private async Task<JsonElement> WaitAnyWith(
        Func<int, ElementLocator, string?, ElementProbe> probe, params WaitAnyBranch[] conditions) =>
        GuardrailScope.Parse(await WaitAnyTool.WaitForAny(
            new SceneStore(Services()), new SessionTarget(), conditions, probe, timeoutMs: WaitMs,
            processId: Environment.ProcessId, cancellationToken: TestContext.Current.CancellationToken));

    private static void SkipWithoutOcr() => Assert.SkipWhen(
        OcrEngine.TryCreateFromUserProfileLanguages() is null, "No Windows OCR component.");

    // The other side holds the same elements and one text target, as a read that succeeded would.
    private static void ShouldProveNothingAgainstReadText(SceneCapture unread)
    {
        SceneCapture read = Scene() with
        {
            Elements = [.. Scene().Elements, TruthDriver.Element("t1", "ocr_text", "Saved", "ocr")],
        };

        unread.Truncated.Should().BeTrue();
        unread.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
        unread.Gaps.Should().HaveFlag(SceneGaps.Stopped);
        VerifiedSceneTool.ComputeDiff(unread, read).HasChanges.Should().BeFalse();
        VerifiedSceneTool.ComputeDiff(read, unread).HasChanges.Should().BeFalse();
    }

    private static (bool Passed, object? Evidence) CheckPinned(SceneExpectation expect)
    {
        TruthHarness harness = new();
        SceneStore.Entry entry = harness.Observe();
        harness.Driver.Pinned = _ =>
            throw new TargetNotRespondingException(Handle, Environment.ProcessId, "its content cannot be read");
        return ElementExpectation.Check(
            harness.Store.Services, Environment.ProcessId, expect, entry.Capture.Elements[0], entry.Capture);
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
        (_, _) =>
        {
            bool answers = ++_probes > _silentFirst && _probes <= _answers;
            _onProbe();
            return answers;
        },
        (Graphics graphics, IntPtr _, out int win32Error) =>
        {
            graphics.Clear(++_prints == 1 ? Color.Black : Color.White);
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
