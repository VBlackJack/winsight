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

using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>
/// Every batch step that brings a window forward hands the batch check to the
/// invoker. The focus is scripted on a process and a window that do not exist.
/// </summary>
[Collection("DesktopInputLease")]
public sealed class BatchRaisedWindowCheckTests
{
    private const int Pid = 999_999_930;
    private const long Handle = 0x7FFF_FF00;
    private const int OffScreen = -30_000;
    private const string Refused = "policy_denied: scripted refusal.";

    private static readonly WindowBounds Bounds = new(OffScreen, OffScreen, 100, 100);

    [Fact]
    public void Each_step_that_raises_a_window_asks_before_it_sends()
    {
        Assert.SkipWhen(UserActivityMonitor.ReadSessionLocked() == true, "The Windows session is locked.");
        CaptureStore store = new(new FakeProbe());
        string capture = store.Add(new ScreenshotResult(
            "shot.png", 100, 100, DateTime.UnixEpoch, new WindowIdentity(Pid, Handle, Bounds),
            Region: new WindowRegion(0, 0, 100, 100)));
        ActionInvoker invoker = new()
        {
            FocusProcess = (_, _) => WindowFocusResult.Ok(new IntPtr(Handle), "scripted"),
            FocusHandle = (window, title, _) => WindowFocusResult.Ok(window, title),
        };
        StepRunner runner = new(
            invoker, new ElementWaiter(), new ElementStateReader(), new WindowCapture(),
            NativeForegroundReader.Instance, sessionLock: () => null, yield: () => null, captures: store);
        List<(int ProcessId, long Window)> asked = [];
        BatchGuard guard = new((_, _) => null, (processId, window) =>
        {
            asked.Add((processId, window));
            return OperationResult.Failure(Refused);
        });
        BatchStep[] steps =
        [
            new("type_keys", Text: "a"),
            new("key_chord", Chord: "Ctrl+A"),
            new("click_point", X: 1, Y: 1, FocusWindow: true, CaptureId: capture),
            new("scroll_point", X: 1, Y: 1, Delta: 1, FocusWindow: true, CaptureId: capture),
        ];

        BatchResult result = runner.Run(
            steps, Pid, stopOnError: false, maxDurationMs: null, dryRun: false, stopOnForegroundChange: false,
            observer: null, guard, TestContext.Current.CancellationToken);

        result.Steps.Select(step => step.Error).Should().Equal(Refused, Refused, Refused, Refused);
        asked.Should().Equal(Enumerable.Repeat((Pid, Handle), steps.Length));
    }

    // Typing finds its element before it raises the window, so the raise is pinned on its own.
    [Fact]
    public void Raising_a_window_for_typing_asks_before_it_answers()
    {
        List<(int ProcessId, long Window)> asked = [];
        ActionInvoker invoker = new() { FocusHandle = (window, title, _) => WindowFocusResult.Ok(window, title) };

        OperationResult? refused = invoker.BringForward(new IntPtr(Handle), "scripted", Pid, (processId, window) =>
        {
            asked.Add((processId, window));
            return OperationResult.Failure(Refused);
        });

        refused!.Error.Should().Be(Refused);
        asked.Should().Equal((Pid, Handle));
    }

    private sealed class FakeProbe : ICaptureWindowProbe
    {
        public CaptureWindowState? Read(long handle) =>
            handle == Handle ? new CaptureWindowState(Pid, DateTime.UnixEpoch, Bounds, "scripted") : null;
    }
}
