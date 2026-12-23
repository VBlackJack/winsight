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
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Desktop;
using Xunit;

namespace Winsight.Core.Tests;

[SupportedOSPlatform("windows")]
public sealed class DesktopLayoutTests
{
    private static readonly MonitorReading Primary = Monitor(true, 0, 0);
    private static readonly MonitorReading Left = Monitor(false, -1920, 0);
    private static readonly MonitorReading Above = Monitor(false, 0, -1080);
    private static readonly MonitorReading Right = Monitor(false, 1920, 0);

    [Fact]
    public void The_primary_monitor_comes_first_then_left_to_right_top_to_bottom()
    {
        IReadOnlyList<MonitorReading> ordered = DesktopLayout.Order([Right, Above, Primary, Left]);

        ordered.Should().Equal(Primary, Left, Above, Right);
    }

    [Theory]
    [InlineData(100, 100, 1)]
    [InlineData(-1000, 100, 2)]
    [InlineData(-100, 100, 1)]
    [InlineData(5000, 100, null)]
    public void A_window_belongs_to_the_monitor_holding_most_of_it(int left, int top, int? expected)
    {
        IReadOnlyList<MonitorReading> ordered = DesktopLayout.Order([Primary, Left]);

        DesktopLayout.MonitorOf(Window(1, new WindowBounds(left, top, 400, 300)), ordered).Should().Be(expected);
    }

    [Fact]
    public void A_minimized_window_is_on_no_monitor_and_says_so()
    {
        WindowReading window = Window(1, new WindowBounds(10, 10, 100, 100)) with { IsMinimized = true };

        DesktopLayout.MonitorOf(window, [Primary]).Should().BeNull();
        DesktopLayout.State(window).Should().Be("minimized");
        DesktopLayout.State(window with { IsMinimized = false, IsMaximized = true }).Should().Be("maximized");
        DesktopLayout.State(window with { IsMinimized = false }).Should().Be("normal");
    }

    [Fact]
    public void A_window_is_occluded_only_when_one_window_above_covers_its_visible_frame()
    {
        WindowReading below = Window(2, new WindowBounds(100, 100, 200, 200)) with
        {
            Frame = new WindowBounds(107, 100, 186, 193),
        };
        WindowReading covering = Window(1, new WindowBounds(107, 100, 186, 193));
        WindowReading partly = Window(1, new WindowBounds(107, 100, 100, 193));

        DesktopLayout.IsOccluded([covering, below], 1, [Primary]).Should().BeTrue();
        DesktopLayout.IsOccluded([partly, below], 1, [Primary]).Should().BeFalse();
        DesktopLayout.IsOccluded([below, covering], 0, [Primary]).Should().BeFalse();
    }

    [Fact]
    public void The_part_of_a_window_outside_every_monitor_needs_no_cover()
    {
        WindowReading maximized = Window(1, new WindowBounds(0, 0, 1920, 1040));
        WindowReading overTheEdge = Window(2, new WindowBounds(1700, 200, 600, 400));

        DesktopLayout.IsOccluded([maximized, overTheEdge], 1, [Primary]).Should().BeTrue();
    }

    [Fact]
    public void A_window_across_two_monitors_needs_a_cover_on_each()
    {
        WindowReading onPrimary = Window(1, new WindowBounds(0, 0, 1920, 1040));
        WindowReading onRight = Window(2, new WindowBounds(1920, 0, 1920, 1040));
        WindowReading across = Window(3, new WindowBounds(1700, 200, 600, 400));

        DesktopLayout.IsOccluded([onPrimary, across], 1, [Primary, Right]).Should().BeFalse();
        DesktopLayout.IsOccluded([onPrimary, onRight, across], 2, [Primary, Right]).Should().BeTrue();
    }

    [Fact]
    public void A_window_on_no_monitor_is_not_reported_occluded()
    {
        WindowBounds bounds = new(5000, 100, 200, 200);

        DesktopLayout.IsOccluded([Window(1, bounds), Window(2, bounds)], 1, [Primary]).Should().BeFalse();
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void A_window_that_shows_nothing_covers_nothing(
        bool minimized, bool cloaked, bool zeroAlpha, bool clickThrough)
    {
        WindowBounds bounds = new(0, 0, 500, 500);
        WindowReading above = Window(1, bounds) with
        {
            IsMinimized = minimized,
            IsCloaked = cloaked,
            IsZeroAlpha = zeroAlpha,
            IsClickThrough = clickThrough,
        };

        DesktopLayout.IsOccluded([above, Window(2, bounds)], 1, [Primary]).Should().BeFalse();
    }

    [Fact]
    public void The_inventory_leaves_out_cloaked_tool_and_empty_windows_but_keeps_untitled_ones()
    {
        WindowReading window = Window(1, new WindowBounds(0, 0, 10, 10)) with { Title = string.Empty };

        DesktopLayout.IsListed(window).Should().BeTrue();
        DesktopLayout.IsListed(window with { IsCloaked = true }).Should().BeFalse();
        DesktopLayout.IsListed(window with { IsToolWindow = true }).Should().BeFalse();
        DesktopLayout.IsListed(window with { Bounds = new WindowBounds(0, 0, 0, 10) }).Should().BeFalse();
    }

    [Theory]
    [InlineData(1280, 720, null, 1.0)]
    [InlineData(3840, 2160, null, 1568.0 / 3840)]
    [InlineData(2160, 3840, null, 1568.0 / 3840)]
    [InlineData(3840, 2160, 0.5, 0.5)]
    [InlineData(3840, 2160, 1.0, 2576.0 / 3840)]
    [InlineData(1920, 1080, 1.0, 1.0)]
    [InlineData(3840, 2160, 0.1, 0.1)]
    public void The_image_scale_respects_the_default_and_maximum_long_edge(
        int width, int height, double? requested, double expected)
    {
        DesktopImageSizing.Scale(width, height, requested).Should().BeApproximately(expected, 1e-9);
    }

    private static MonitorReading Monitor(bool primary, int left, int top) =>
        new(primary, new WindowBounds(left, top, 1920, 1080), new WindowBounds(left, top, 1920, 1040), 96);

    private static WindowReading Window(long handle, WindowBounds bounds) =>
        new(handle, 100, "app", "title", "class", bounds);
}
