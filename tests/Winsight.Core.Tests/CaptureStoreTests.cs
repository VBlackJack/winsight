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
using Winsight.Core.Modules.Capture;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class CaptureStoreTests
{
    private const int ProcessId = 4321;
    private const long Handle = 0x1234;

    private static readonly DateTime Started = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    private readonly FakeProbe _probe = new()
    {
        State = new CaptureWindowState(ProcessId, Started, new WindowBounds(100, 50, 800, 600), "Settings dialog"),
    };

    [Fact]
    public void An_image_pixel_becomes_a_window_point_on_the_captured_window_where_it_is_now()
    {
        CaptureStore store = new(_probe);
        string id = store.Add(Shot());
        _probe.State = _probe.State! with { Bounds = new WindowBounds(300, 200, 800, 600) };

        bool resolved = store.TryResolvePoint(id, ProcessId, 0, 0, null, out CapturedPoint point, out _);

        resolved.Should().BeTrue();
        (point.X, point.Y).Should().Be((11, 21));
        point.Window.Should().Be(new WindowIdentity(ProcessId, Handle, new WindowBounds(300, 200, 800, 600)));
    }

    [Theory]
    [InlineData(200, 0)]
    [InlineData(0, 100)]
    [InlineData(-1, 0)]
    public void A_pixel_outside_the_image_is_out_of_bounds(int x, int y)
    {
        CaptureStore store = new(_probe);
        string id = store.Add(Shot());

        bool resolved = store.TryResolvePoint(id, ProcessId, x, y, null, out _, out OperationResult? refusal);

        resolved.Should().BeFalse();
        refusal!.Error.Should().StartWith("point_out_of_bounds:");
        Data(refusal).GetProperty("width").GetInt32().Should().Be(200);
        Data(refusal).GetProperty("height").GetInt32().Should().Be(100);
    }

    [Fact]
    public void An_unknown_id_is_refused()
    {
        CaptureStore store = new(_probe);

        bool resolved = store.TryResolvePoint("nope", ProcessId, 0, 0, null, out _, out OperationResult? refusal);

        resolved.Should().BeFalse();
        refusal!.Error.Should().StartWith("capture_unknown:");
        Data(refusal).GetProperty("code").GetString().Should().Be("capture_unknown");
    }

    [Fact]
    public void The_oldest_capture_is_forgotten_beyond_the_capacity()
    {
        CaptureStore store = new(_probe);
        string oldest = store.Add(Shot());
        string second = store.Add(Shot());
        for (int i = 0; i < CaptureStore.Capacity - 1; i++)
        {
            store.Add(Shot());
        }

        store.TryResolvePoint(oldest, ProcessId, 0, 0, null, out _, out OperationResult? refusal).Should().BeFalse();
        store.TryResolvePoint(second, ProcessId, 0, 0, null, out _, out _).Should().BeTrue();
        refusal!.Error.Should().StartWith("capture_unknown:");
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("resized")]
    [InlineData("handle_reused")]
    [InlineData("process_restarted")]
    [InlineData("other_target")]
    [InlineData("other_title")]
    public void A_capture_that_no_longer_describes_the_target_is_stale(string change)
    {
        CaptureStore store = new(_probe);
        string id = store.Add(Shot());
        CaptureWindowState state = _probe.State!;
        _probe.State = change switch
        {
            "closed" => null,
            "resized" => state with { Bounds = new WindowBounds(100, 50, 801, 600) },
            "handle_reused" => state with { ProcessId = ProcessId + 1 },
            "process_restarted" => state with { ProcessStartTimeUtc = Started.AddMinutes(1) },
            _ => state,
        };
        int target = change == "other_target" ? ProcessId + 1 : ProcessId;
        string title = change == "other_title" ? "Main window" : "settings";

        bool resolved = store.TryResolvePoint(id, target, 0, 0, title, out _, out OperationResult? refusal);

        resolved.Should().BeFalse();
        refusal!.Error.Should().StartWith("capture_stale:");
        Data(refusal).GetProperty("code").GetString().Should().Be("capture_stale");
        Data(refusal).GetProperty("captureId").GetString().Should().Be(id);
    }

    private static ScreenshotResult Shot() => new(
        "shot.png",
        200,
        100,
        Started,
        new WindowIdentity(ProcessId, Handle, new WindowBounds(100, 50, 800, 600)),
        Scale: 0.5,
        Region: new WindowRegion(10, 20, 400, 200));

    private static JsonElement Data(OperationResult result) =>
        JsonSerializer.SerializeToElement(result.Data, JsonSerializerOptions.Web);

    private sealed class FakeProbe : ICaptureWindowProbe
    {
        public CaptureWindowState? State { get; set; }

        public CaptureWindowState? Read(long handle) => handle == Handle ? State : null;
    }
}
