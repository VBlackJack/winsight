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
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>Closing on a shared host closes one window, never the host.</summary>
public sealed class SharedHostCloseTests : IDisposable
{
    private readonly FrameDesktop _desktop = new();

    public void Dispose() => _desktop.Restore();

    [Fact]
    public void Close_without_a_handle_closes_the_launched_frame_only()
    {
        SessionTarget target = Launched();

        JsonElement result = _desktop.Close(target);

        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        _desktop.ClosePosted.Should().Equal(FrameDesktop.Frame);
        _desktop.MainWindowCloses.Should().Be(0);
        target.ProcessId.Should().BeNull();
    }

    [Fact]
    public void Closing_another_frame_keeps_the_target_and_closing_the_kept_one_clears_it()
    {
        SessionTarget target = Launched();

        _desktop.Close(target, windowHandle: FrameDesktop.OtherFrame);
        target.ProcessId.Should().Be(FrameDesktop.FramePid);
        _desktop.Close(target, windowHandle: FrameDesktop.Frame);

        target.ProcessId.Should().BeNull();
    }

    [Theory]
    [InlineData(FrameDesktop.HostName, false)]
    [InlineData(FrameDesktop.HostName, true)]
    [InlineData("explorer", false)]
    public void A_shared_host_without_a_kept_window_is_not_closed(string name, bool force)
    {
        ToolAccessPolicy.ReadProcessName = _ => new ProcessNameReading(true, name);

        JsonElement result = _desktop.Close(new SessionTarget(), force, FrameDesktop.FramePid);

        GuardrailScope.Code(result).Should().Be("shared_host_process", result.ToString());
        result.GetProperty("error").GetString().Should().Contain("windowHandle").And.NotContain("killed");
        _desktop.MainWindowCloses.Should().Be(0);
        _desktop.ClosePosted.Should().BeEmpty();
    }

    [Fact]
    public void A_refused_kill_suggests_the_kept_window()
    {
        JsonElement result = _desktop.Close(Launched(), force: true);

        GuardrailScope.Code(result).Should().Be("shared_host_process", result.ToString());
        result.GetProperty("data").GetProperty("suggestedArgs").GetProperty("windowHandle").GetInt64()
            .Should().Be(FrameDesktop.Frame);
        _desktop.ClosePosted.Should().BeEmpty();
    }

    [Fact]
    public void A_frame_that_stays_open_lists_only_itself_and_what_it_owns()
    {
        SessionTarget target = Launched();
        _desktop.Stays = true;

        JsonElement result = _desktop.Close(target);

        GuardrailScope.Code(result).Should().Be("still_open", result.ToString());
        result.GetProperty("data").GetProperty("blockingWindows").EnumerateArray()
            .Select(window => window.GetProperty("windowHandle").GetInt64())
            .Should().BeEquivalentTo([FrameDesktop.Frame, FrameDesktop.Owned]);
    }

    private SessionTarget Launched()
    {
        SessionTarget target = new();
        JsonElement result = _desktop.Launch(target);
        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        return target;
    }
}
