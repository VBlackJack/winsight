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

using System.Runtime.Versioning;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A kept window that is gone or reused, and the answers that go with it.</summary>
[SupportedOSPlatform("windows")]
public sealed class SharedHostFollowUpTests : IDisposable
{
    private readonly FrameDesktop _desktop = new();

    public void Dispose() => _desktop.Restore();

    [Fact]
    public void A_launched_window_that_is_already_gone_is_reported_as_closed()
    {
        SessionTarget target = Launched();
        _desktop.Gone = true;

        JsonElement result = _desktop.Close(target);

        AssertAlreadyClosed(result, target);
    }

    [Fact]
    public void A_kept_handle_reused_by_another_application_is_not_closed()
    {
        SessionTarget target = Launched();
        _desktop.Shown = FrameDesktop.OtherAppPid;

        target.Current!.Shows(FrameDesktop.FramePid, FrameDesktop.Frame).Should().BeFalse();
        JsonElement result = _desktop.Close(target);

        AssertAlreadyClosed(result, target);
    }

    [Fact]
    public void A_minimized_kept_window_is_still_the_target()
    {
        SessionTarget target = Launched();
        _desktop.Detached = true;

        target.Current!.Shows(FrameDesktop.FramePid, FrameDesktop.Frame).Should().BeTrue();
    }

    [Fact]
    public void An_ended_frame_host_is_still_reported_as_exited()
    {
        SessionTarget target = Launched();
        _desktop.HostEnded = true;
        ToolAccessPolicy.ReadProcessName = _ => new ProcessNameReading(false, null);

        JsonElement result = _desktop.Close(target);

        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        result.GetProperty("data").GetProperty("alreadyExited").GetBoolean().Should().BeTrue();
        target.ProcessId.Should().BeNull();
    }

    [Theory]
    [InlineData(WindowAction.Move)]
    [InlineData(WindowAction.Activate)]
    public void An_unreadable_frame_after_an_action_does_not_say_that_nothing_was_sent(WindowAction action)
    {
        _desktop.Scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");
        _desktop.Detached = true;
        OperationResult applied = OperationResult.OkWith(new WindowStateResult(
            FrameDesktop.Frame, FrameDesktop.Title, action.ToString(), WindowManager.StateNormal, 0, 0, 10, 10, true));

        OperationResult result = ManageWindowTool.CheckShown(
            new WindowManager(), FrameDesktop.FramePid, action, applied);

        result.Success.Should().BeFalse();
        result.Error.Should().StartWith("frame_content_unknown:").And.Contain("was applied")
            .And.NotContain("nothing was sent");
    }

    [Fact]
    public void A_batch_without_a_process_reports_a_replaced_target()
    {
        DateTime started = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SessionTarget target = new(_ => started);
        target.Set(FrameDesktop.AppPid);
        started = started.AddMinutes(1);

        JsonElement result = GuardrailScope.Parse(RunStepsTool.RunSteps(
            new StepRunner(new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), new WindowCapture()),
            new DiagnosticsObserver(), target, [new BatchStep("click", AutomationId: "X")],
            dryRun: true, cancellationToken: TestContext.Current.CancellationToken));

        GuardrailScope.Code(result).Should().Be("target_process_replaced", result.ToString());
    }

    [Fact]
    public void The_texts_do_not_ask_for_set_target_after_a_launch()
    {
        string description = typeof(SessionTargetTool).GetMethod(nameof(SessionTargetTool.SetTarget))!
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false)
            .Cast<System.ComponentModel.DescriptionAttribute>().Single().Description;

        description.Should().Contain("launch_app already sets the target").And.NotContain("right after launch_app");
    }

    [Fact]
    public void An_alias_given_to_launch_app_brings_back_the_launched_frame_only()
    {
        SessionTarget target = new();
        _desktop.Launch(target, alias: "calc").GetProperty("success").GetBoolean().Should().BeTrue();
        target.Set(FrameDesktop.AppPid);

        target.TrySwitch("calc", out _, out string error).Should().BeTrue(error);

        target.Current!.Shows(FrameDesktop.FramePid, FrameDesktop.Frame).Should().BeTrue();
        target.Current!.Shows(FrameDesktop.FramePid, FrameDesktop.OtherFrame).Should().BeFalse();
    }

    [Theory]
    [InlineData("not an alias", true)]
    [InlineData("calc", false)]
    public void An_alias_that_cannot_be_bound_is_refused_before_the_launch(string alias, bool setAsTarget)
    {
        SessionTarget target = new();

        JsonElement result = _desktop.Launch(target, alias, setAsTarget);

        GuardrailScope.Code(result).Should().Be("invalid_arguments", result.ToString());
        _desktop.ListWindows(null).Should().BeEmpty();
    }

    [Fact]
    public void The_target_listing_titles_only_the_windows_of_the_target()
    {
        SessionTarget target = Launched();

        string launched = ListWindowsTool.RenderTarget(_desktop.ListWindows(FrameDesktop.FramePid), target.Current);
        target.Set(FrameDesktop.FramePid);
        string set = ListWindowsTool.RenderTarget(_desktop.ListWindows(FrameDesktop.FramePid), target.Current);

        launched.Should().Contain(FrameDesktop.Title).And.NotContain(FrameDesktop.OtherTitle);
        set.Should().Contain(FrameDesktop.Title).And.Contain(FrameDesktop.OtherTitle);
    }

    private static void AssertAlreadyClosed(JsonElement result, SessionTarget target)
    {
        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        result.GetProperty("data").GetProperty("alreadyClosed").GetBoolean().Should().BeTrue();
        result.GetProperty("data").GetProperty("windowHandle").GetInt64().Should().Be(FrameDesktop.Frame);
        target.ProcessId.Should().BeNull();
    }

    private SessionTarget Launched()
    {
        SessionTarget target = new();
        JsonElement result = _desktop.Launch(target);
        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        return target;
    }
}
