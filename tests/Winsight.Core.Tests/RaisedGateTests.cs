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
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>A scene action asks what a raised window shows before it sends anything.</summary>
public sealed class RaisedGateTests
{
    private const int Pid = 999_999_931;
    private const string Refused = "policy_denied: scripted refusal.";

    private static readonly WindowIdentity First = new(Pid, 1, new WindowBounds(0, 0, 10, 10));
    private static readonly WindowIdentity Second = new(Pid, 2, new WindowBounds(0, 0, 10, 10));

    private readonly List<string> _calls = [];
    private readonly HashSet<long> _minimized = [];

    [Theory]
    [InlineData("activate", false, false, "Focus")]
    [InlineData("set_value", false, false, "Focus")]
    [InlineData("focus", false, false, "Focus")]
    [InlineData("key_chord", false, false, "Focus")]
    [InlineData("activate", false, true, "Pointer")]
    [InlineData("drag_to", false, true, "Pointer")]
    [InlineData("scroll_into_view", false, false, "None")]
    [InlineData("activate", true, false, "InPlace")]
    [InlineData("scroll_into_view", true, false, "None")]
    public void An_action_is_checked_when_it_takes_the_focus_or_moves_the_pointer(
        string action, bool backgroundOnly, bool usesPointer, string expected) =>
        RaisedGate.ApproachOf(action, backgroundOnly, usesPointer).ToString().Should().Be(expected);

    [Fact]
    public void A_minimized_window_is_checked_after_the_focus_and_before_the_dispatch()
    {
        _minimized.Add(First.Handle);

        OperationResult? result = Open(Allow, WindowApproach.Focus, First);

        result.Should().BeNull();
        _calls.Should().Equal("focus", "check 1", "dispatch");
    }

    [Fact]
    public void A_window_that_is_not_minimized_is_checked_without_the_focus()
    {
        OperationResult? result = Open(Allow, WindowApproach.Focus, First);

        result.Should().BeNull();
        _calls.Should().Equal("check 1", "dispatch");
    }

    [Fact]
    public void A_refusal_without_the_focus_is_the_refusal_alone()
    {
        OperationResult? result = Open(Refuse, WindowApproach.Focus, First);

        result!.Error.Should().Be(Refused);
        _calls.Should().Equal("check 1");
    }

    [Fact]
    public void A_refusal_after_the_focus_dispatches_nothing_and_says_the_focus_moved()
    {
        _minimized.Add(First.Handle);

        OperationResult? result = Open(Refuse, WindowApproach.Focus, First);

        result!.Error.Should().StartWith(Refused).And.Contain("asked to take the keyboard focus");
        _calls.Should().Equal("focus", "check 1");
    }

    [Fact]
    public void A_refusal_before_the_pointer_moves_is_the_refusal_alone()
    {
        OperationResult? result = Open(Refuse, WindowApproach.Pointer, First);

        result!.Error.Should().Be(Refused);
        _calls.Should().Equal("check 1");
    }

    [Fact]
    public void Each_window_of_the_action_is_asked_once()
    {
        Open(Allow, WindowApproach.Pointer, First, First, Second);

        _calls.Should().Equal("check 1", "check 2", "dispatch");
    }

    [Fact]
    public void An_action_that_stays_in_place_is_not_checked()
    {
        Open(Refuse, WindowApproach.None, First);

        _calls.Should().Equal("dispatch");
    }

    [Fact]
    public void A_refusal_of_a_call_in_place_dispatches_nothing_and_takes_no_focus()
    {
        _minimized.Add(First.Handle);

        OperationResult? result = Open(
            Refuse, RaisedGate.ApproachOf("activate", backgroundOnly: true, usesPointer: false), First);

        result!.Error.Should().Be(Refused);
        _calls.Should().Equal("check 1");
    }

    [Fact]
    public void Without_a_check_the_focus_is_left_to_the_action()
    {
        Open(null, WindowApproach.Focus, First);

        _calls.Should().Equal("dispatch");
    }

    private OperationResult? Open(RaisedWindowCheck? check, WindowApproach approach, params WindowIdentity[] windows) =>
        RaisedGate.Open(
            check, approach, windows, _minimized.Contains, () => _calls.Add("focus"), () => _calls.Add("dispatch"));

    private OperationResult? Allow(int processId, long windowHandle)
    {
        _calls.Add("check " + windowHandle);
        return null;
    }

    private OperationResult? Refuse(int processId, long windowHandle)
    {
        _calls.Add("check " + windowHandle);
        return OperationResult.Failure(Refused);
    }
}
