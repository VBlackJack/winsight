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
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Desktop;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>The frame host is one process showing many applications.</summary>
[SupportedOSPlatform("windows")]
public sealed class SharedHostTargetTests : IDisposable
{
    private readonly FrameDesktop _desktop = new();

    public void Dispose() => _desktop.Restore();

    [Fact]
    public void Only_the_launched_frame_is_drawn_and_titled()
    {
        SessionTarget target = Launched();

        (List<long> printed, JsonElement windows) = Observe(target);

        printed.Should().Equal(FrameDesktop.Frame);
        windows.ToString().Should().Contain(FrameDesktop.Title).And.NotContain(FrameDesktop.OtherTitle);
    }

    [Fact]
    public void A_set_target_after_a_launch_forgets_the_launched_frame()
    {
        SessionTarget target = Launched();
        target.Set(FrameDesktop.FramePid, "host");
        target.TrySwitch("host", out _, out _).Should().BeTrue();

        (List<long> printed, _) = Observe(target);

        printed.Should().HaveCount(2);
    }

    [Fact]
    public void A_frame_host_set_by_the_caller_counts_every_frame()
    {
        SessionTarget target = new();
        target.Set(FrameDesktop.FramePid);

        (List<long> printed, JsonElement windows) = Observe(target);

        printed.Should().HaveCount(2);
        windows.ToString().Should().Contain(FrameDesktop.OtherTitle);
    }

    [Fact]
    public void A_launch_on_the_frame_host_says_that_the_process_is_shared()
    {
        JsonElement result = _desktop.Launch(new SessionTarget());

        result.GetProperty("data").GetProperty("hint").GetString().Should()
            .Contain($"{FrameDesktop.FramePid}").And.Contain("windowTitle");
    }

    [Fact]
    public void The_window_listing_uses_the_same_frames_as_the_observation()
    {
        SessionTarget target = Launched();

        string listed = ListWindowsTool.RenderFor(
            _desktop.ListWindows(null), target.Current, processId: null, includeTitles: false);

        listed.Should().Contain(FrameDesktop.Title).And.NotContain(FrameDesktop.OtherTitle);
    }

    [Fact]
    public void A_target_whose_id_went_to_another_process_is_dropped()
    {
        DateTime started = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SessionTarget target = new(_ => started);
        target.Set(FrameDesktop.AppPid, "app");
        started = started.AddMinutes(1);

        target.TryResolve(null, out _, out string error).Should().BeFalse();

        error.Should().StartWith("target_process_replaced:").And.Contain("set_target");
        target.ProcessId.Should().BeNull();
        AgentFailure.TargetRefused(error).Data.Should().NotBeNull();
        target.TrySwitch("app", out _, out string switched).Should().BeFalse();
        switched.Should().StartWith("target_process_replaced:");
        target.Aliases.Should().BeEmpty();
    }

    [Fact]
    public void An_unreadable_start_time_keeps_the_target()
    {
        DateTime? started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SessionTarget target = new(_ => started);
        target.Set(FrameDesktop.AppPid);
        started = null;

        target.ProcessId.Should().Be(FrameDesktop.AppPid);
    }

    private SessionTarget Launched()
    {
        SessionTarget target = new();
        JsonElement result = _desktop.Launch(target);
        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        return target;
    }

    private static (List<long> Printed, JsonElement Windows) Observe(SessionTarget target, bool includeOtherWindows = false)
    {
        FakeDesktopReader reader = new();
        FakeDesktopPainter painter = new();
        reader.Windows.Add(Reading(FrameDesktop.OtherFrame, FrameDesktop.OtherTitle, new(400, 100, 300, 200)));
        reader.Windows.Add(Reading(FrameDesktop.Frame, FrameDesktop.Title, new(10, 100, 300, 200)));
        CallToolResult result = ObserveDesktopTool.Observe(
            new DesktopObserver(reader, painter), target,
            new DesktopHost(null, false, _ => { }), includeImage: !includeOtherWindows,
            includeOtherWindows: includeOtherWindows);
        JsonElement json = GuardrailScope.Parse(((TextContentBlock)result.Content[0]).Text);
        return (painter.Printed, json.GetProperty("data").GetProperty("windows"));
    }

    private static WindowReading Reading(long handle, string title, WindowBounds bounds) =>
        new(handle, FrameDesktop.FramePid, FrameDesktop.HostName, title, "ApplicationFrameWindow", bounds);
}
