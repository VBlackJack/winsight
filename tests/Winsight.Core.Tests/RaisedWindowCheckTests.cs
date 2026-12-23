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

/// <summary>
/// Every action that brings a window forward asks before it sends anything. The
/// focus is scripted on a process that does not exist, so nothing reaches a window.
/// </summary>
[Collection("DesktopInputLease")]
public sealed class RaisedWindowCheckTests
{
    private const int Pid = 999_999_930;
    private const long Handle = 0x7FFF_FF00;
    private const string Refused = "policy_denied: scripted refusal.";

    private readonly List<(int ProcessId, long Window)> _asked = [];

    [Fact]
    public void Type_keys_asks_after_the_focus() =>
        AssertRefused(invoker => invoker.TypeKeys(Pid, "a", raisedCheck: Refuse));

    [Fact]
    public void A_key_chord_asks_after_the_focus() =>
        AssertRefused(invoker => invoker.SendKeyChord(Pid, "Ctrl+A", raisedCheck: Refuse));

    [Fact]
    public void A_point_action_asks_after_the_focus()
    {
        WindowIdentity window = new(Pid, Handle, new WindowBounds(0, 0, 100, 100));

        AssertRefused(invoker => invoker.ClickPoint(
            Pid, 1, 1, expectedWindow: window, focusWindow: true, raisedCheck: Refuse));
        _asked.Clear();
        AssertRefused(invoker => invoker.ScrollPoint(
            Pid, 1, 1, 1, focusWindow: true, expectedWindow: window, raisedCheck: Refuse));
        _asked.Clear();
        AssertRefused(invoker => invoker.HoverPoint(
            Pid, 1, 1, focusWindow: true, expectedWindow: window, raisedCheck: Refuse));
    }

    [Fact]
    public void A_drag_asks_after_the_focus() =>
        AssertRefused(invoker => invoker.Drag(
            Pid, new DragEndpoint(null, 1, 1), new DragEndpoint(null, 2, 2), raisedCheck: Refuse));

    private void AssertRefused(Func<ActionInvoker, OperationResult> act)
    {
        Assert.SkipWhen(UserActivityMonitor.ReadSessionLocked() == true, "The Windows session is locked.");
        ActionInvoker invoker = new()
        {
            FocusProcess = (_, _) => WindowFocusResult.Ok(new IntPtr(Handle), "scripted"),
            FocusHandle = (window, title, _) => WindowFocusResult.Ok(window, title),
        };

        OperationResult result = act(invoker);

        result.Error.Should().Be(Refused);
        _asked.Should().Equal((Pid, Handle));
    }

    private OperationResult? Refuse(int processId, long windowHandle)
    {
        _asked.Add((processId, windowHandle));
        return OperationResult.Failure(Refused);
    }
}
