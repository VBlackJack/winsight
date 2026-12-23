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

using System.ComponentModel;
using System.Reflection;
using System.Runtime.Versioning;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Desktop;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>What observe_desktop says, and remembers, about the pixels it refuses.</summary>
[SupportedOSPlatform("windows")]
public sealed class ObserveDesktopRefusalTests
{
    [Fact]
    public void The_description_says_when_a_pixel_is_unowned() =>
        Description().Should().Contain("a pixel on a window of another process than the call's");

    // A screen copy draws such a window exactly, so the statement cannot cover it.
    [Fact]
    public void The_description_limits_flat_windows_to_the_composed_picture() =>
        Description().Should().Contain(
            "in a composed picture, a window that does not respond, cannot be printed or is stretched by " +
            "Windows to its monitor's scale is flat too");

    private static string Description() => typeof(ObserveDesktopTool)
        .GetMethod(nameof(ObserveDesktopTool.ObserveDesktop))!
        .GetCustomAttribute<DescriptionAttribute>()!.Description;

    // A target window that is hung is not the same refusal as a window that may not be shown.
    [Fact]
    public void The_picture_tells_a_masked_window_from_one_that_gave_no_pixels()
    {
        WindowBounds bounds = new(10, 10, 100, 100);
        FakeDesktopReader reader = new();
        reader.Windows.Add(new WindowReading(1, 11, "app", "a", "class", bounds, IsHung: true));
        reader.Windows.Add(new WindowReading(2, 22, "chat", "b", "class", bounds));
        DesktopObserver desktop = new(reader, new FakeDesktopPainter());

        DesktopImage image = desktop.Capture(
            reader.Monitors[0],
            new DesktopImageRequest(DesktopImageMode.TargetOnly, _ => true, TargetProcessId: 11))!;

        image.Capture.Windows.Select(window => (window.Flat, window.Masked))
            .Should().Equal((true, false), (true, true));
    }
}
