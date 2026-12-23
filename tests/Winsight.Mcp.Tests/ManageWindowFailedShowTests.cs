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
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>manage_window restores a window and then fails: what it shows is still judged.</summary>
public sealed class ManageWindowFailedShowTests : IDisposable
{
    private const int FramePid = 999_999_922;
    private const int AppPid = 999_999_912;
    private const long Frame = 0x7FFF_FC00;
    private const string FocusFailure = "Focus did not move.";

    private readonly GuardrailScope _scope = new();
    private readonly GuardSeams _seams = new();
    private readonly List<long> _minimized = [];
    private int _waits;

    public ManageWindowFailedShowTests()
    {
        _scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass")
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null)
            .Set(ToolAccessPolicy.DryRunVariable, null);
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == FramePid ? "ApplicationFrameHost" : "keepass");
        ToolAccessPolicy.HostedByFrame = _ => [];
        ToolAccessPolicy.IsOwnHost = _ => false;
        ToolAccessPolicy.Wait = _ => _waits++;
        ToolAccessPolicy.ReadSessionLock = () => null;
        ToolAccessPolicy.ReadYield = () => null;
        ManageWindowTool.MinimizeWindow = (_, _, handle) =>
        {
            _minimized.Add(handle);
            return OperationResult.Ok();
        };
    }

    public void Dispose()
    {
        _seams.Dispose();
        _scope.Dispose();
    }

    [Fact]
    public void A_denied_application_restored_by_a_failed_activation_is_put_away_again()
    {
        ToolAccessPolicy.HostedInWindow = _ => [AppPid];

        JsonElement result = Activate(WindowManager.StateNormal);

        GuardrailScope.Code(result).Should().Be("policy_denied", result.ToString());
        _minimized.Should().Equal(Frame);
    }

    [Theory]
    [InlineData(WindowManager.StateNormal, true)]
    [InlineData(WindowManager.StateMinimized, false)]
    public void Unknown_content_keeps_the_failure_and_a_minimized_window_is_not_waited_for(
        string state, bool waited)
    {
        ToolAccessPolicy.HostedInWindow = _ => [];

        JsonElement result = Activate(state);

        result.GetProperty("success").GetBoolean().Should().BeFalse();
        result.GetProperty("error").GetString().Should().Be(FocusFailure);
        (_waits > 0).Should().Be(waited);
        _minimized.Should().BeEmpty();
    }

    private static JsonElement Activate(string stateAfter) =>
        GuardrailScope.Parse(ManageWindowTool.ManageWindow(
            new WindowManager(new FailingFocus(stateAfter)), new SessionTarget(), "activate", processId: FramePid));

    private sealed class FailingFocus(string stateAfter) : IWindowSurface
    {
        public int? OwnerOf(long windowHandle) => FramePid;

        public List<(IntPtr Handle, string Title)> VisibleWindows(int processId) => [(new IntPtr(Frame), "Vault")];

        public IDisposable AcquireInputLease() => new MemoryStream();

        public WindowFocusResult Focus(IntPtr window, string title, int processId) =>
            WindowFocusResult.Failure(FocusFailure);

        public (string State, WindowBounds Bounds)? Read(IntPtr window) =>
            (stateAfter, new WindowBounds(0, 0, 100, 100));
    }
}
