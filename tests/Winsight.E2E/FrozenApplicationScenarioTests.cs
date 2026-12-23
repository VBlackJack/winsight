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
using System.Runtime.InteropServices;
using System.Text.Json;
using FlaUI.Core.Definitions;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.E2E;

/// <summary>
/// An application that stops answering while it is read: every later call ends in time and says so.
/// The scenarios share one frozen sample and change nothing in it.
/// </summary>
[Trait("Category", "E2E")]
public class FrozenApplicationScenarioTests(FrozenApplicationFixture fixture)
    : IClassFixture<FrozenApplicationFixture>
{
    private const int AbsenceTimeoutMs = 1000;
    private const string AbsentElementId = "NoSuchElement";
    private const string Goal = "click increment";

    [Fact]
    public void The_first_walk_freezes_the_sample()
    {
        fixture.WindowStoppedAnswering.Should().BeTrue();
    }

    [Fact]
    public void The_walk_that_froze_returns_what_it_had_read_and_says_it_is_incomplete()
    {
        fixture.FirstWalk.Should().NotBeNull(
            $"the walk should return within its bound (it was watched for {fixture.FirstWalkDuration})");
        SceneCapture walk = fixture.FirstWalk!;

        walk.Truncated.Should().BeTrue();
        walk.TruncationReason.Should().Be(TraversalTruncationReasons.ComError);
        walk.Elements.Select(element => element.Locator.AutomationId)
            .Should().Contain("FirstOrdinaryButton").And.Contain("SecondOrdinaryButton")
            .And.NotContain("FreezeOnReadButton");
        walk.Elements.Should().NotContain(
            element => element.Role == nameof(ControlType.Unknown) ||
                element.Role == nameof(ControlType.Button) && element.Name.Length == 0,
            "an element made of fallbacks would pass for one that was read");
        walk.SurfaceHint.Should().StartWith(TargetNotRespondingException.Code);
    }

    [Fact]
    public void A_window_capture_fails_in_time()
    {
        Action capture = () => fixture.Run(() => new WindowCapture().Capture(
            fixture.ProcessId, fixture.OutputPath("window")));

        capture.Should().Throw<TargetNotRespondingException>();
    }

    [Fact]
    public void A_screen_capture_still_returns_an_image()
    {
        string path = fixture.OutputPath("screen");

        ScreenshotResult screenshot = fixture.Run(() => new WindowCapture().Capture(
            fixture.ProcessId, path, captureSource: CaptureSource.Screen, allowOccluded: true));

        screenshot.Width.Should().BePositive();
        File.Exists(path).Should().BeTrue();
    }

    [Fact]
    public void A_frame_for_ocr_fails_in_time()
    {
        Action capture = () => fixture.Run(() =>
        {
            using CapturedFrame frame = new WindowCapture().CaptureFrame(fixture.ProcessId);
            return true;
        });

        capture.Should().Throw<TargetNotRespondingException>();
    }

    [Fact]
    public void A_client_area_capture_fails_in_time()
    {
        Action capture = () => fixture.Run(() => new WindowCapture().CaptureClientArea(
            fixture.ProcessId, fixture.OutputPath("client")));

        capture.Should().Throw<TargetNotRespondingException>();
    }

    [Fact]
    public void Reading_an_element_says_the_target_does_not_answer()
    {
        OperationResult result = fixture.Run(() => new ElementStateReader().Read(
            fixture.ProcessId, new ElementLocator(AutomationId: "CountLabel")));

        result.Success.Should().BeFalse();
        result.Error.Should().StartWith(TargetNotRespondingException.Code + ":")
            .And.NotContain("No top-level window");
    }

    [Fact]
    public void The_absence_of_an_element_is_not_established()
    {
        OperationResult result = fixture.Run(() => new ElementWaiter().Wait(
            fixture.ProcessId, new ElementLocator(AutomationId: AbsentElementId), WaitCondition.NotExists,
            timeoutMs: AbsenceTimeoutMs));

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(TargetNotRespondingException.Code);
    }

    [Fact]
    public void Describe_says_its_list_is_incomplete()
    {
        (bool truncated, string? reason) = fixture.Run(() =>
        {
            _ = new AffordanceScanner().DescribeWithBudget(
                fixture.ProcessId, null, AffordanceScanner.DefaultMaxResults,
                out bool cut, out string? why);
            return (cut, why);
        });

        truncated.Should().BeTrue();
        reason.Should().Be(TraversalTruncationReasons.ComError);
    }

    [Fact]
    public void Observe_says_its_elements_are_incomplete()
    {
        string answer = fixture.Run(() => AgentExperienceTool.Observe(
            new WindowDiscovery(), new AffordanceScanner(), new WindowCapture(), new SessionTarget(),
            new SessionMemory(), processId: fixture.ProcessId));

        ShouldSayItsScanWasCut(answer);
    }

    [Fact]
    public void Plan_steps_says_it_planned_from_an_incomplete_list()
    {
        string answer = fixture.Run(() => AgentExperienceTool.PlanSteps(
            new AffordanceScanner(), new SessionTarget(), new SessionMemory(), Goal,
            processId: fixture.ProcessId));

        ShouldSayItsScanWasCut(answer);
    }

    [Fact]
    public void Repair_locator_says_it_searched_an_incomplete_list()
    {
        string answer = fixture.Run(() => AgentExperienceTool.RepairLocator(
            new AffordanceScanner(), new SessionTarget(), new SessionMemory(), "increment",
            processId: fixture.ProcessId));

        ShouldSayItsScanWasCut(answer);
    }

    [Fact]
    public void Acting_on_an_element_observed_before_the_freeze_sends_nothing()
    {
        SceneAction action = new(
            fixture.ObservationBeforeFreeze, fixture.IncrementRef, "activate",
            new SceneExpectation("name", "Count: 1", new ElementLocator(AutomationId: "CountLabel")),
            BackgroundOnly: true);

        using JsonDocument answer = JsonDocument.Parse(fixture.Run(
            () => VerifiedSceneTool.Act(fixture.Scenes, action).GetAwaiter().GetResult()));

        JsonElement result = answer.RootElement;
        result.GetProperty("status").GetString().Should().Be("blocked", result.ToString());
        result.GetProperty("dispatched").GetBoolean().Should().BeFalse();
        result.GetProperty("message").GetString().Should().StartWith(TargetNotRespondingException.Code + ":");
    }

    [Fact]
    public void The_tree_inspection_fails_in_time()
    {
        Action inspect = () => fixture.Run(() => new UiTreeInspector().Inspect(fixture.ProcessId));

        inspect.Should().Throw<TargetNotRespondingException>();
    }

    private static void ShouldSayItsScanWasCut(string answer)
    {
        using JsonDocument document = JsonDocument.Parse(answer);
        JsonElement data = document.RootElement.GetProperty("data");

        data.GetProperty("truncated").GetBoolean().Should().BeTrue(answer);
        data.GetProperty("truncationReason").GetString().Should().Be(TraversalTruncationReasons.ComError);
    }
}

/// <summary>
/// One sample with the window that freezes when read, frozen by a first walk of the whole process.
/// </summary>
public sealed class FrozenApplicationFixture : IDisposable
{
    private const string FreezeArgument = "--freeze-on-read";
    private const string MainWindowTitle = "Winsight Sample - Counter";
    private const string FreezingWindowTitle = "Winsight Sample - Freezes when read";
    private const string ReadyElementId = "CountLabel";
    private const string ActedElementId = "IncrementButton";
    private const int MaximumElements = 500;
    private const int WindowPollMs = 100;
    private const int ProbeTimeoutMs = 1000;
    private const int ExitTimeoutMs = 5000;
    private static readonly TimeSpan WindowBound = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FirstWalkBound = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CallBound = TimeSpan.FromSeconds(20);

    private readonly string _outputDirectory =
        Path.Combine(AppContext.BaseDirectory, $"frozen-{Guid.NewGuid():N}");
    private readonly Process _process;

    public FrozenApplicationFixture()
    {
        ProcessDpiAwareness.TryEnablePerMonitorV2();
        string executablePath = SampleAppLocator.ResolveExecutablePath();
        File.Exists(executablePath).Should().BeTrue(
            $"the sample app must be built before running E2E tests (looked at: {executablePath})");
        ProcessStartInfo startInfo = new(executablePath) { UseShellExecute = false };
        startInfo.ArgumentList.Add(FreezeArgument);
        _process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start sample app.");
        try
        {
            OperationResult ready = new ElementWaiter().Wait(
                _process.Id, new ElementLocator(AutomationId: ReadyElementId), WaitCondition.Exists,
                windowTitle: MainWindowTitle);
            ready.Success.Should().BeTrue(ready.Error);
            (ObservationBeforeFreeze, IncrementRef) = ObserveMainWindow();
            IntPtr freezing = WaitForFreezingWindow();
            Answers(freezing, (int)WindowBound.TotalMilliseconds)
                .Should().BeTrue("nothing has read the name of its button yet");
            Directory.CreateDirectory(_outputDirectory);

            Stopwatch elapsed = Stopwatch.StartNew();
            Task<SceneCapture> walk = Task.Run(
                () => new UiaSceneDriver().Capture(_process.Id, null, MaximumElements));
            bool returned = Ends(walk, FirstWalkBound);
            FirstWalkDuration = elapsed.Elapsed;
            // Asked before the kill, which would make the answer meaningless.
            // A process that has exited does not answer either; that is not a frozen window.
            WindowStoppedAnswering = !Answers(freezing, ProbeTimeoutMs) && !_process.HasExited;
            if (returned)
            {
                FirstWalk = walk.GetAwaiter().GetResult();
            }
            else
            {
                Kill();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int ProcessId => _process.Id;

    public SceneStore Scenes { get; } = new();

    /// <summary>An observation of the main window alone, taken while the sample still answered.</summary>
    public string ObservationBeforeFreeze { get; }

    public string IncrementRef { get; }

    /// <summary>Null when the walk did not return within its bound.</summary>
    public SceneCapture? FirstWalk { get; }

    public TimeSpan FirstWalkDuration { get; }

    public bool WindowStoppedAnswering { get; }

    /// <summary>The path of one image, in a directory deleted with the fixture.</summary>
    public string OutputPath(string kind) => Path.Combine(_outputDirectory, $"{kind}.png");

    /// <summary>Run one call in a bounded time; a call that does not end kills the sample, then fails.</summary>
    public T Run<T>(Func<T> call)
    {
        _process.HasExited.Should().BeFalse("the scenarios need the frozen sample alive");
        Task<T> task = Task.Run(call);
        bool ended = Ends(task, CallBound);
        if (!ended)
        {
            Kill();
        }
        ended.Should().BeTrue($"the call should end within {CallBound}");
        return task.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        Kill();
        _process.Dispose();
        if (Directory.Exists(_outputDirectory))
        {
            Directory.Delete(_outputDirectory, recursive: true);
        }
    }

    // The title keeps the walk out of the window that freezes when read.
    private (string Observation, string Ref) ObserveMainWindow()
    {
        using JsonDocument observed = JsonDocument.Parse(VerifiedSceneTool.Observe(
            Scenes, new SessionTarget(), _process.Id, MainWindowTitle));
        string observation = observed.RootElement.GetProperty("data").GetProperty("id").GetString()!;
        SceneElement button = Scenes.Get(observation)!.Capture.Elements
            .Single(element => element.Locator.AutomationId == ActedElementId);
        return (observation, button.Ref);
    }

    // A faulted task has ended too: its exception is read by the caller.
    private static bool Ends(Task task, TimeSpan bound) =>
        ((IAsyncResult)task).AsyncWaitHandle.WaitOne(bound);

    // Native enumeration only: a UIA read of that window would freeze it before the walk under test.
    private IntPtr WaitForFreezingWindow()
    {
        WindowDiscovery discovery = new();
        Stopwatch elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < WindowBound)
        {
            if (discovery.List(_process.Id).FirstOrDefault(w => w.Title == FreezingWindowTitle) is { } window)
            {
                return new IntPtr(window.WindowHandle);
            }
            Thread.Sleep(WindowPollMs);
        }
        throw new InvalidOperationException($"The window \"{FreezingWindowTitle}\" did not open.");
    }

    private void Kill()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(ExitTimeoutMs);
        }
    }

    private static bool Answers(IntPtr window, int timeoutMs) =>
        NativeMethods.SendMessageTimeout(
            window, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.SMTO_ABORTIFHUNG, (uint)timeoutMs, out _) != IntPtr.Zero;

    private static class NativeMethods
    {
        public const uint WM_NULL = 0;
        public const uint SMTO_ABORTIFHUNG = 0x0002;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SendMessageTimeout(
            IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeoutMs, out IntPtr result);
    }
}
