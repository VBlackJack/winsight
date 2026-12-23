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
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Desktop;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A pixel of a stretched window is refused without asking to wait: it is never composed.</summary>
[SupportedOSPlatform("windows")]
public sealed class StretchedPixelRefusalTests
{
    private const long StretchedHandle = 0x10;
    private const int Left = 100;
    private const int Top = 100;
    private const int Width = 300;
    private const int Height = 200;

    [Fact]
    public void The_refusal_names_the_screen_capture_and_is_not_retryable()
    {
        FakeDesktopReader reader = new();
        reader.Windows.Add(new WindowReading(
            StretchedHandle, Environment.ProcessId, "app", "Old ledger", "class",
            new WindowBounds(Left, Top, Width, Height), IsStretched: true));
        SessionTarget target = new();
        target.Set(Environment.ProcessId);
        CaptureStore store = new();
        CallToolResult observed = ObserveDesktopTool.Observe(
            new DesktopObserver(reader, new FakeDesktopPainter()), target,
            new DesktopHost(CaptureSetting: null, Locked: false, _ => { }),
            includeImage: true, captures: store);
        JsonElement data = JsonDocument.Parse(observed.Content.OfType<TextContentBlock>().Single().Text)
            .RootElement.GetProperty("data");
        JsonElement image = data.GetProperty("image");
        JsonElement monitor = data.GetProperty("monitors")[0].GetProperty("bounds");
        int x = (Left + (Width / 2) - monitor.GetProperty("left").GetInt32()) *
            image.GetProperty("width").GetInt32() / monitor.GetProperty("width").GetInt32();
        int y = (Top + (Height / 2) - monitor.GetProperty("top").GetInt32()) *
            image.GetProperty("height").GetInt32() / monitor.GetProperty("height").GetInt32();

        store.TryResolvePoint(
                image.GetProperty("captureId").GetString()!, Environment.ProcessId, x, y, null,
                out _, out OperationResult? refusal)
            .Should().BeFalse();

        refusal!.Error.Should().StartWith("capture_point_unowned:")
            .And.Contain("waiting changes nothing")
            .And.Contain("capture_screenshot with captureSource=\"screen\"")
            .And.Contain("captureId")
            .And.NotContain("set_target")
            .And.NotContain("Wait and call");
        JsonSerializer.SerializeToElement(refusal.Data).GetProperty("retryable").GetBoolean().Should().BeFalse();
    }
}
