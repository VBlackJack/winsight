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

using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A minimized packaged application shows its content only once it was brought forward.</summary>
public sealed class FrameContentGuardTests : IDisposable
{
    private const string Denied = ToolAccessPolicy.DeniedProcessNamesVariable;
    private const int FramePid = 999_999_920;
    private const int AppPid = 999_999_910;
    private const long Frame = 0x7FFF_FE00;

    private readonly GuardrailScope _scope = new GuardrailScope();
    private readonly GuardSeams _seams = new();
    private int _waits;
    private int _reads;

    public FrameContentGuardTests()
    {
        _scope.Set(Denied, "keepass").Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == FramePid ? "ApplicationFrameHost" : "keepass");
        ToolAccessPolicy.HostedByFrame = _ => [];
        ToolAccessPolicy.IsOwnHost = _ => false;
        ToolAccessPolicy.Wait = _ => _waits++;
    }

    public void Dispose()
    {
        _seams.Dispose();
        _scope.Dispose();
    }

    [Fact]
    public void A_content_attached_late_is_still_judged_by_the_deny_list()
    {
        ToolAccessPolicy.HostedInWindow = _ => _reads++ == 0 ? [] : [AppPid];

        OperationResult? refused = ToolAccessPolicy.RaisedWindowRefusal(FramePid, Frame);

        Code(refused!).Should().Be("policy_denied");
        _waits.Should().Be(1);
    }

    [Fact]
    public void A_content_that_never_shows_is_unknown_and_may_be_retried()
    {
        ToolAccessPolicy.HostedInWindow = _ => [];

        OperationResult? refused = ToolAccessPolicy.RaisedWindowRefusal(FramePid, Frame);

        Code(refused!).Should().Be("frame_content_unknown");
        Data(refused!).GetProperty("retryable").GetBoolean().Should().BeTrue();
        _waits.Should().BeGreaterThan(1);
    }

    [Theory]
    [InlineData(null, FramePid)]
    [InlineData("keepass", AppPid)]
    public void Nothing_is_read_without_a_deny_list_or_outside_the_frame_host(string? list, int processId)
    {
        _scope.Set(Denied, list);
        ToolAccessPolicy.HostedInWindow = _ => throw new InvalidOperationException("not to be read");

        ToolAccessPolicy.RaisedWindowRefusal(processId, Frame).Should().BeNull();
        _waits.Should().Be(0);
    }

    [Fact]
    public void A_batch_stops_before_a_read_once_a_step_brought_a_denied_application_forward()
    {
        UnlockedSession.Require();
        ScriptedWaits waits = new()
        {
            Script = (_, _) =>
            {
                ToolAccessPolicy.HostedByFrame = _ => [AppPid];
                return OperationResult.Ok();
            },
        };
        BatchStep wait = new("wait", AutomationId: "x", Condition: "exists");

        JsonElement run = GuardrailScope.Parse(RunStepsTool.RunSteps(
            waits.Runner(), new DiagnosticsObserver(), new SessionTarget(), [wait, wait, wait],
            processId: FramePid, stopOnError: false, cancellationToken: TestContext.Current.CancellationToken));

        waits.Calls.Should().Be(1, run.ToString());
        JsonElement steps = run.GetProperty("steps");
        steps.GetArrayLength().Should().Be(2);
        steps[1].GetProperty("data").GetProperty("code").GetString().Should().Be("policy_denied");
    }

    [Theory]
    [InlineData("activate", true)]
    [InlineData("activate", false)]
    public void Manage_window_puts_a_denied_application_away_again(string action, bool denied)
    {
        ToolAccessPolicy.HostedInWindow = _ => [AppPid];
        _scope.Set(Denied, denied ? "keepass" : "other");
        ToolAccessPolicy.ReadSessionLock = () => null;
        ToolAccessPolicy.ReadYield = () => null;
        List<long> minimized = [];
        ManageWindowTool.MinimizeWindow = (_, _, handle) =>
        {
            minimized.Add(handle);
            return OperationResult.Ok();
        };

        JsonElement result = GuardrailScope.Parse(ManageWindowTool.ManageWindow(
            new WindowManager(new ShownSurface()), new SessionTarget(), action, processId: FramePid));

        if (denied)
        {
            GuardrailScope.Code(result).Should().Be("policy_denied", result.ToString());
            minimized.Should().Equal(Frame);
        }
        else
        {
            result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
            minimized.Should().BeEmpty();
        }
    }

    private static JsonElement Data(OperationResult result) =>
        JsonSerializer.SerializeToElement(result.Data, Serialization.JsonOptions.Default);

    private static string? Code(OperationResult result) => Data(result).GetProperty("code").GetString();

    private sealed class ShownSurface : IWindowSurface
    {
        public int? OwnerOf(long windowHandle) => FramePid;

        public List<(IntPtr Handle, string Title)> VisibleWindows(int processId) => [(new IntPtr(Frame), "Vault")];

        public IDisposable AcquireInputLease() => new MemoryStream();

        public WindowFocusResult Focus(IntPtr window, string title, int processId) =>
            WindowFocusResult.Ok(window, title);

        public (string State, WindowBounds Bounds)? Read(IntPtr window) =>
            (WindowManager.StateNormal, new WindowBounds(0, 0, 100, 100));
    }
}
