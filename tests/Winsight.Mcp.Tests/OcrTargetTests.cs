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
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>Recognized text is placed in the window that was read, or nowhere.</summary>
public sealed class OcrTargetTests
{
    private const long MainHandle = 42;
    private const long OtherHandle = 7;

    [Fact]
    public void Ocr_targets_belong_to_the_window_that_was_read()
    {
        WindowDescriptor[] windows = [Window(MainHandle, "Main"), Window(OtherHandle, "Dialog")];
        WindowIdentity read = new(1, OtherHandle, new WindowBounds(100, 200, 300, 400));

        SceneElement target = OcrTargets.From(Ocr(read), windows).Should().ContainSingle().Subject;

        target.Window.Should().Be(read);
        target.Bounds.Should().Be(new WindowBounds(105, 206, 30, 10));
        target.Identity.Should().StartWith($"ocr:{OtherHandle}:");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ocr_text_of_an_unknown_window_gives_no_target(bool unknown)
    {
        WindowIdentity? read = unknown ? new WindowIdentity(1, OtherHandle, new WindowBounds(0, 0, 10, 10)) : null;

        OcrTargets.From(Ocr(read), [Window(MainHandle, "Main")]).Should().BeEmpty();
    }

    private static WindowDescriptor Window(long handle, string title) =>
        new(1, handle, title, "app", handle == MainHandle, 0, 0, 800, 600);

    private static VisualTextResult Ocr(WindowIdentity? window) =>
        new("en", "Word", [new VisualTextLine("Word", new WindowRegion(5, 6, 30, 10), [])],
            new WindowRegion(0, 0, 300, 400), 1, Window: window);
}
