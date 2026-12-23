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
using Winsight.Core.Modules.Processes;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// The raised-window check on a popup of the frame host, and ahead of the pattern
/// call of a click. Nothing is brought forward or sent.
/// </summary>
public sealed class FramePopupAndClickTests : IDisposable
{
    private const int FramePid = 999_999_921;
    private const int AppPid = 999_999_911;
    private const long Window = 0x7FFF_FD00;
    private const string MenuClass = "#32768";

    private readonly GuardrailScope _scope = new();
    private readonly GuardSeams _seams = new();
    private readonly Func<long, string> _classOf = ToolAccessPolicy.WindowClassOf;
    private int _waits;

    public FramePopupAndClickTests()
    {
        _scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass")
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == FramePid ? "ApplicationFrameHost" : "keepass");
        ToolAccessPolicy.HostedByFrame = _ => [];
        ToolAccessPolicy.IsOwnHost = _ => false;
        ToolAccessPolicy.Wait = _ => _waits++;
        ToolAccessPolicy.HostedInWindow = _ => [];
    }

    public void Dispose()
    {
        ToolAccessPolicy.WindowClassOf = _classOf;
        _seams.Dispose();
        _scope.Dispose();
    }

    [Fact]
    public void A_popup_of_the_frame_host_shows_no_application_and_is_not_waited_for()
    {
        ToolAccessPolicy.WindowClassOf = _ => MenuClass;

        ToolAccessPolicy.RaisedWindowRefusal(FramePid, Window).Should().BeNull();
        _waits.Should().Be(0);
    }

    [Theory]
    [InlineData(FrameHostProcesses.FrameWindowClass)]
    [InlineData("")]
    public void A_frame_or_an_unreadable_window_without_content_is_still_unknown(string windowClass)
    {
        ToolAccessPolicy.WindowClassOf = _ => windowClass;

        OperationResult? refused = ToolAccessPolicy.RaisedWindowRefusal(FramePid, Window);

        Code(refused!).Should().Be(ToolAccessPolicy.FrameContentUnknownCode);
        _waits.Should().BeGreaterThan(0);
    }

    [Fact]
    public void An_unread_window_is_told_to_be_restored_when_it_is_minimized()
    {
        ToolAccessPolicy.WindowClassOf = _ => FrameHostProcesses.FrameWindowClass;

        OperationResult? refused = ToolAccessPolicy.RaisedWindowRefusal(FramePid, Window);

        refused!.Error.Should().Contain($"manage_window(action=\"restore\", windowHandle={Window})");
    }

    [Theory]
    [InlineData(true, ToolAccessPolicy.PolicyDeniedCode)]
    [InlineData(false, ToolAccessPolicy.FrameContentUnknownCode)]
    public void A_refused_window_gets_neither_the_focus_nor_the_pattern_call(bool attached, string code)
    {
        ToolAccessPolicy.WindowClassOf = _ => FrameHostProcesses.FrameWindowClass;
        ToolAccessPolicy.HostedInWindow = _ => attached ? [AppPid] : [];
        int calls = 0;

        OperationResult result = ActionInvoker.AfterRaisedCheck(
            ToolAccessPolicy.RaisedWindowRefusal, FramePid, new IntPtr(Window), () => Count(ref calls));

        Code(result).Should().Be(code);
        calls.Should().Be(0);
    }

    [Fact]
    public void A_permitted_window_gets_the_call()
    {
        int calls = 0;

        OperationResult result = ActionInvoker.AfterRaisedCheck(
            static (_, _) => null, FramePid, new IntPtr(Window), () => Count(ref calls));

        result.Success.Should().BeTrue();
        calls.Should().Be(1);
    }

    private static OperationResult Count(ref int calls)
    {
        calls++;
        return OperationResult.Ok();
    }

    private static string? Code(OperationResult result) =>
        JsonSerializer.SerializeToElement(result.Data, Serialization.JsonOptions.Default)
            .GetProperty("code").GetString();
}
