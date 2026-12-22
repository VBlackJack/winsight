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
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

[Collection("DesktopInputLease")]
public sealed class DesktopInputLeaseTests
{
    [Fact]
    public void Lease_is_reentrant_on_its_owning_thread()
    {
        using DesktopInputLease first = DesktopInputLease.Acquire();
        using DesktopInputLease second = DesktopInputLease.Acquire(0);
    }

    [Fact]
    public void An_active_person_refuses_an_input_lease_but_not_one_without_input()
    {
        List<string> calls = new();
        DesktopInputLease.Services services = Recording(calls, yieldRefusal: UserActive);

        Action withInput = () => { using DesktopInputLease lease = DesktopInputLease.Acquire(LeaseWaitMs, sendsInput: true, services); };
        withInput.Should().Throw<InvalidOperationException>().WithMessage(UserActive);
        calls.Should().Equal("lock", "begin");

        calls.Clear();
        using (DesktopInputLease lease = DesktopInputLease.Acquire(LeaseWaitMs, sendsInput: false, services)) { }

        // No injection window: one would make the person's own input read as Winsight's.
        calls.Should().Equal("lock");
    }

    [Fact]
    public void A_locked_session_refuses_a_lease_without_input()
    {
        DesktopInputLease.Services services = Recording(new List<string>(), lockRefusal: SessionLocked);

        Action attempt = () => { using DesktopInputLease lease = DesktopInputLease.Acquire(LeaseWaitMs, sendsInput: false, services); };

        attempt.Should().Throw<InvalidOperationException>().WithMessage(SessionLocked);
    }

    [Fact]
    public void An_input_lease_opens_and_closes_its_injection_window_once()
    {
        List<string> calls = new();
        DesktopInputLease.Services services = Recording(calls);

        using (DesktopInputLease outer = DesktopInputLease.Acquire(LeaseWaitMs, sendsInput: true, services))
        {
            using DesktopInputLease inner = DesktopInputLease.Acquire(0, sendsInput: true, services);
            using DesktopInputLease silent = DesktopInputLease.Acquire(0, sendsInput: false, services);
        }

        calls.Should().Equal("lock", "begin", "end");
    }

    [Fact]
    public void Input_cannot_be_nested_in_a_lease_without_input()
    {
        List<string> calls = new();
        DesktopInputLease.Services services = Recording(calls);

        using (DesktopInputLease outer = DesktopInputLease.Acquire(LeaseWaitMs, sendsInput: false, services))
        {
            using DesktopInputLease silent = DesktopInputLease.Acquire(0, sendsInput: false, services);
            Action nested = () => { using DesktopInputLease lease = DesktopInputLease.Acquire(0, sendsInput: true, services); };
            nested.Should().Throw<InvalidOperationException>();
        }

        // The thread is clean again once the outer lease is released.
        using (DesktopInputLease after = DesktopInputLease.Acquire(LeaseWaitMs, sendsInput: true, services)) { }
        calls.Should().Equal("lock", "lock", "begin", "end");
    }

    [Theory]
    [InlineData("focus")]
    [InlineData("key_chord")]
    [InlineData("right_click")]
    [InlineData("double_click")]
    [InlineData("drag_to")]
    public void The_driver_refuses_a_background_action_that_needs_focus_or_pointer(string action)
    {
        WindowIdentity window = new(0, 0, new WindowBounds(0, 0, 10, 10));
        SceneElement node = new(
            "e1", "uia", "Button", "Go", null, true, true, false, null, new WindowBounds(0, 0, 5, 5), [action],
            window, new ElementLocator(Name: "Go"), "1");
        bool dispatched = false;

        OperationResult result = new UiaSceneDriver().Act(
            node, new SceneAction("o", "e1", action, new SceneExpectation("any_change"), BackgroundOnly: true), [],
            () => dispatched = true);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("backgroundOnly").And.Contain(action);
        dispatched.Should().BeFalse();
    }

    private const int LeaseWaitMs = 5000;
    private const string UserActive = "user_active: test";
    private const string SessionLocked = "session_locked: test";

    private static DesktopInputLease.Services Recording(
        List<string> calls, string? lockRefusal = null, string? yieldRefusal = null)
    {
        string? Record(string call, string? refusal)
        {
            calls.Add(call);
            return refusal;
        }
        return new DesktopInputLease.Services(
            () => Record("lock", lockRefusal), () => Record("begin", yieldRefusal), () => calls.Add("end"));
    }

    [Fact]
    public async Task Another_process_is_excluded_and_abandoned_ownership_is_recovered()
    {
        using Process self = Process.GetCurrentProcess();
        ProcessStartInfo start = new("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add(@"$m = [Threading.Mutex]::new($false, 'Local\Winsight.DesktopInput." + self.SessionId + "'); $null=$m.WaitOne(); [Console]::WriteLine('locked'); $null=[Console]::ReadLine()");
        using Process child = Process.Start(start)!;
        try
        {
            string? ready = await child.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            ready.Should().Be("locked");
            Action attempt = () => { using DesktopInputLease lease = DesktopInputLease.Acquire(0); };
            attempt.Should().Throw<TimeoutException>();
            child.Kill();
            await child.WaitForExitAsync(TestContext.Current.CancellationToken);
            using DesktopInputLease recovered = DesktopInputLease.Acquire();
        }
        finally { if (!child.HasExited) child.Kill(); }
    }
}
