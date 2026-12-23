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

/// <summary>A window Windows stretches is never drawn: its print would be misplaced.</summary>
[SupportedOSPlatform("windows")]
public sealed class ObserveDesktopStretchedTests
{
    private const long StretchedHandle = 0x10;
    private const string StretchedTitle = "Old ledger";

    private readonly FakeDesktopReader _reader = new();
    private readonly FakeDesktopPainter _painter = new();
    private readonly SessionTarget _target = new();

    public ObserveDesktopStretchedTests()
    {
        _target.Set(Environment.ProcessId);
        _reader.Windows.Add(new WindowReading(
            StretchedHandle, Environment.ProcessId, "app", StretchedTitle, "class",
            new WindowBounds(100, 100, 300, 200), IsStretched: true));
    }

    [Fact]
    public void A_stretched_window_is_not_printed_and_the_warning_says_why()
    {
        JsonElement data = Observe(includeOtherWindows: false);

        _painter.Printed.Should().BeEmpty();
        data.GetProperty("image").GetProperty("maskedWindows").GetInt32().Should().Be(1);
        data.GetProperty("warning").GetString().Should()
            .StartWith("1 window(s) not drawn")
            .And.Contain("observe_scene")
            .And.Contain("captureSource=\"screen\"")
            .And.NotContain(StretchedTitle);
    }

    [Fact]
    public void A_screen_copy_is_exact_so_nothing_is_said()
    {
        JsonElement data = Observe(includeOtherWindows: true);

        _painter.ScreenCopies.Should().Be(1);
        data.GetProperty("image").GetProperty("maskedWindows").GetInt32().Should().Be(0);
        data.TryGetProperty("warning", out _).Should().BeFalse();
    }

    private JsonElement Observe(bool includeOtherWindows)
    {
        CallToolResult result = ObserveDesktopTool.Observe(
            new DesktopObserver(_reader, _painter), _target,
            new DesktopHost(CaptureSetting: null, Locked: false, _ => { }),
            includeImage: true, includeOtherWindows: includeOtherWindows);
        string text = result.Content.OfType<TextContentBlock>().Single().Text;
        return JsonDocument.Parse(text).RootElement.GetProperty("data");
    }
}
