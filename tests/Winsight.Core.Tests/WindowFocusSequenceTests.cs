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
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class WindowFocusSequenceTests
{
    private static readonly IntPtr Target = new(0x10);
    private static readonly IntPtr Other = new(0x20);
    private const uint OwnThread = 1;
    private const uint TargetThread = 2;
    private const uint OtherThread = 3;

    [Fact]
    public void A_maximized_window_is_not_restored()
    {
        FakeFocus backend = new();

        WindowFocusResult result = WindowFocus.FocusWindow(Target, "lab", 42, backend);

        result.Success.Should().BeTrue(result.Error);
        backend.Calls.Should().NotContain("restore").And.Contain("raise");
    }

    [Fact]
    public void A_minimized_window_is_restored_and_awaited_before_it_is_raised()
    {
        FakeFocus backend = new() { IconicReads = 3 };

        WindowFocus.FocusWindow(Target, "lab", 42, backend).Success.Should().BeTrue();

        backend.Calls.Should().ContainInOrder("restore", "wait", "raise");
        backend.IconicReads.Should().Be(0);
    }

    [Fact]
    public void A_window_that_stays_minimized_is_refused()
    {
        FakeFocus backend = new() { IconicReads = int.MaxValue };

        WindowFocusResult result = WindowFocus.FocusWindow(Target, "lab", 42, backend);

        result.Error.Should().StartWith("window_not_restored:");
        backend.Calls.Should().NotContain("raise");
    }

    [Fact]
    public void A_hung_target_is_refused_without_touching_it()
    {
        FakeFocus backend = new() { Hung = Target, IconicReads = 1 };

        WindowFocusResult result = WindowFocus.FocusWindow(Target, "lab", 42, backend);

        result.Error.Should().StartWith("target_not_responding:");
        backend.Calls.Should().BeEmpty();
    }

    [Fact]
    public void A_target_busy_for_a_second_is_waited_for()
    {
        FakeFocus backend = new() { BusyMs = 1000 };

        WindowFocusResult result = WindowFocus.FocusWindow(Target, "lab", 42, backend);

        result.Success.Should().BeTrue(result.Error);
        backend.Probes.Should().Equal((Target, 5000), (Other, 500));
    }

    [Fact]
    public void A_person_active_after_a_busy_target_answers_keeps_the_foreground()
    {
        OperationResult refusal = OperationResult.FailureWith("user_active: typing", new { code = "user_active" });
        FakeFocus backend = new() { BusyMs = 1000, IconicReads = 1, Refusal = refusal };

        WindowFocusResult result = WindowFocus.FocusWindow(Target, "lab", 42, backend);

        result.Success.Should().BeFalse();
        result.ToOperationResult().Should().BeSameAs(refusal);
        backend.Rechecks.Should().Equal(7u);
        backend.Calls.Should().BeEmpty();
    }

    [Fact]
    public void A_target_that_answers_at_once_costs_no_second_activity_read()
    {
        FakeFocus backend = new();

        WindowFocus.FocusWindow(Target, "lab", 42, backend).Success.Should().BeTrue();

        backend.Rechecks.Should().BeEmpty();
    }

    [Fact]
    public void A_probe_that_throws_still_ends_the_silent_wait()
    {
        FakeFocus backend = new() { ProbeThrows = true };

        Action focus = () => WindowFocus.FocusWindow(Target, "lab", 42, backend);

        focus.Should().Throw<InvalidOperationException>();
        backend.WaitOpen.Should().BeFalse();
    }

    [Fact]
    public void A_hung_foreground_window_is_not_attached_to()
    {
        FakeFocus backend = new() { Hung = Other };

        WindowFocus.FocusWindow(Target, "lab", 42, backend).Success.Should().BeTrue();

        backend.Calls.Should().Equal("attach 2", "raise", "detach 2");
    }

    private sealed class FakeFocus : IWindowFocusBackend
    {
        public List<string> Calls { get; } = new();

        public IntPtr Hung { get; init; }

        public int IconicReads { get; set; }

        public uint CurrentThreadId => OwnThread;

        public IntPtr ForegroundWindow { get; private set; } = Other;

        public uint ThreadOf(IntPtr window) => window == Target ? TargetThread : OtherThread;

        public List<(IntPtr Window, int TimeoutMs)> Probes { get; } = new();

        /// <summary>How long the target stays busy before it answers again.</summary>
        public int BusyMs { get; init; }

        public long Milliseconds { get; private set; }

        private readonly SilentWait _silent = new();

        public bool WaitOpen => _silent.Since is not null;

        public bool ProbeThrows { get; init; }

        public IDisposable BeginSilentWait() => _silent.Begin(7);

        /// <summary>The refusal that applies once the target has answered.</summary>
        public OperationResult? Refusal { get; init; }

        public List<uint> Rechecks { get; } = new();

        public OperationResult? RefusalAfterWait()
        {
            // Zero when the check runs outside the wait.
            Rechecks.Add(_silent.Since ?? 0);
            return Refusal;
        }

        public bool IsResponding(IntPtr window, int timeoutMs)
        {
            Probes.Add((window, timeoutMs));
            if (ProbeThrows)
            {
                throw new InvalidOperationException("probe failed");
            }
            Milliseconds += window == Target ? BusyMs : 0;
            return window != Hung && timeoutMs >= (window == Target ? BusyMs : 0);
        }

        public bool IsIconic(IntPtr window)
        {
            if (IconicReads <= 0)
            {
                return false;
            }
            IconicReads--;
            return true;
        }

        public WindowBounds? Bounds(IntPtr window) => new(0, 0, 800, 600);

        public void RestoreAsync(IntPtr window) => Calls.Add("restore");

        public bool Raise(IntPtr window)
        {
            Calls.Add("raise");
            ForegroundWindow = window;
            return true;
        }

        public bool Attach(uint thread, uint to, bool attach)
        {
            Calls.Add($"{(attach ? "attach" : "detach")} {to}");
            return true;
        }

        public void Wait(int milliseconds) => Calls.Add("wait");
    }
}
