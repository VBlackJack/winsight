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
using FlaUI.Core.Input;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>What is still checked once the button is down; a script stands in for the pointer.</summary>
[Collection("DesktopInputLease")]
public sealed class DragGuardTests : IDisposable
{
    private const int TargetPid = 10;
    private const int OtherPid = 20;

    private static readonly Point From = new(100, 100);
    private static readonly Point[] Moves = [new(110, 100), new(120, 100), new(130, 100), new(140, 100)];
    private static readonly DragTiming Timing = new(SettleMs: 0, HoldMs: 0, StepDelayMs: 0, DropDelayMs: 0);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
    private readonly StopSignal _stop;

    public DragGuardTests()
    {
        _stop = new StopSignal(Path.Combine(_directory, "stop"));
        StopSignal.Replace(_stop);
    }

    public void Dispose()
    {
        StopSignal.Replace(null);
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void A_stop_during_the_moves_goes_back_and_releases_there()
    {
        ScriptedPointer pointer = new();
        pointer.OnMove = count =>
        {
            // The first move is the one onto the source, before the press.
            if (count == 4)
            {
                _stop.Set();
            }
        };

        OperationResult? result = PointerDispatch.Drag(From, Moves, Timing, driver: pointer);

        result!.Error.Should().StartWith("stopped_by_user:").And.Contain("cancelled before the drop");
        JsonSerializer.SerializeToElement(result.Data).GetProperty("retryable").GetBoolean().Should().BeFalse();
        pointer.ReleasedAt.Should().Be(From);
        pointer.Visited.Should().NotContain(Moves[^1]);
    }

    [Fact]
    public void A_stop_after_the_last_move_is_not_dropped()
    {
        ScriptedPointer pointer = new();
        pointer.OnMove = count =>
        {
            if (count == Moves.Length + 1)
            {
                _stop.Set();
            }
        };

        OperationResult? result = PointerDispatch.Drag(From, Moves, Timing, driver: pointer);

        result!.Error.Should().StartWith("stopped_by_user:");
        pointer.ReleasedAt.Should().Be(From);
    }

    [Theory]
    [InlineData(false, "point_occluded:")]
    [InlineData(true, "policy_denied:")]
    public void Another_owner_under_the_pointer_at_the_end_is_not_dropped_on(bool allowOutOfWindow, string code)
    {
        ScriptedPointer pointer = new();
        List<Point> read = [];

        OperationResult? result = PointerDispatch.Drag(
            From, Moves, Timing, driver: pointer,
            releaseCheck: at => ActionInvoker.ReleaseRefusal(
                at, TargetPid, allowOutOfWindow,
                point =>
                {
                    read.Add(point);
                    return OtherPid;
                },
                owner => $"policy_denied: process {owner}."));

        result!.Error.Should().StartWith(code);
        read.Should().Equal(Moves[^1]);
        pointer.ReleasedAt.Should().Be(From);
    }

    [Fact]
    public void A_window_that_follows_the_pointer_still_drops()
    {
        ScriptedPointer pointer = new();

        OperationResult? result = PointerDispatch.Drag(
            From, Moves, Timing, driver: pointer,
            releaseCheck: at => ActionInvoker.ReleaseRefusal(
                at, TargetPid, allowOutOfWindow: false, _ => TargetPid, recipientRefusal: null));

        result.Should().BeNull();
        pointer.ReleasedAt.Should().Be(Moves[^1]);
    }

    [Fact]
    public void A_permitted_recipient_outside_the_target_still_receives_the_drop()
    {
        ActionInvoker.ReleaseRefusal(Moves[^1], TargetPid, true, _ => OtherPid, _ => null).Should().BeNull();
    }

    private sealed class ScriptedPointer : IPointerDriver
    {
        public Action<int> OnMove { get; set; } = _ => { };

        public List<Point> Visited { get; } = [];

        public Point? ReleasedAt { get; private set; }

        public Point Position { get; private set; }

        public PointerMoveResult MoveTo(Point point)
        {
            Position = point;
            Visited.Add(point);
            OnMove(Visited.Count);
            return new PointerMoveResult(1, 0, point.X, point.Y, new VirtualDesktopBounds(0, 0, 1920, 1080));
        }

        public void Wait(int milliseconds)
        {
        }

        public void Down(MouseButton button)
        {
        }

        public void Up(MouseButton button) => ReleasedAt = Position;

        public void Click(MouseButton button)
        {
        }

        public void DoubleClick(MouseButton button)
        {
        }

        public void Scroll(int notches, bool horizontal)
        {
        }

        public PointerMoveResult? ProbeSetCursorPos(Point point) => null;

        public int DoubleClickGuardMs(MouseButton button) => 0;
    }
}
