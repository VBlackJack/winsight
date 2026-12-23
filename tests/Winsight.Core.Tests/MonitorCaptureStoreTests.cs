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

/// <summary>A pixel of a monitor picture goes to the window drawn there, and nowhere else.</summary>
public sealed class MonitorCaptureStoreTests
{
    private const int TopProcess = 11;
    private const int BottomProcess = 22;
    private const long TopHandle = 0x1;
    private const long BottomHandle = 0x2;

    private static readonly DateTime Started = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    // A monitor left of the primary one, pictured at half size.
    private static readonly WindowBounds Monitor = new(-1920, -200, 1920, 1080);
    private static readonly WindowBounds Top = new(-1800, -100, 400, 300);
    private static readonly WindowBounds Bottom = new(-1900, -150, 1000, 700);

    private readonly FakeProbe _probe = new();

    public MonitorCaptureStoreTests()
    {
        _probe.States[TopHandle] = new CaptureWindowState(TopProcess, Started, Top, "Top");
        _probe.States[BottomHandle] = new CaptureWindowState(BottomProcess, Started, Bottom, "Bottom");
    }

    [Fact]
    public void Where_windows_overlap_the_topmost_one_takes_the_point()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store);

        // Screen (-1700, 0) is image (110, 100) at half size.
        bool resolved = store.TryResolvePoint(id, TopProcess, 110, 100, null, out CapturedPoint point, out _);

        resolved.Should().BeTrue();
        point.Window.Handle.Should().Be(TopHandle);
        point.X.Should().BeInRange(98, 102);
        point.Y.Should().BeInRange(98, 102);
    }

    [Fact]
    public void A_moved_window_still_takes_the_point_it_showed()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store);
        WindowBounds moved = Top with { Left = 40, Top = 60 };
        _probe.States[TopHandle] = _probe.States[TopHandle] with { Bounds = moved };

        store.TryResolvePoint(id, TopProcess, 110, 100, null, out CapturedPoint point, out _).Should().BeTrue();

        point.X.Should().BeInRange(98, 102);
        point.Window.Bounds.Should().Be(moved);
    }

    [Theory]
    [InlineData("resized", "window_resized")]
    [InlineData("closed", "window_closed")]
    [InlineData("restarted", "process_changed")]
    public void A_window_that_is_no_longer_the_one_pictured_is_refused(string change, string reason)
    {
        CaptureStore store = new(_probe);
        string id = Remember(store);
        switch (change)
        {
            case "resized":
                _probe.States[TopHandle] = _probe.States[TopHandle] with { Bounds = Top with { Width = 500 } };
                break;
            case "closed":
                _probe.States.Remove(TopHandle);
                break;
            default:
                _probe.States[TopHandle] = _probe.States[TopHandle] with { ProcessStartTimeUtc = Started.AddHours(1) };
                break;
        }

        store.TryResolvePoint(id, TopProcess, 110, 100, null, out _, out OperationResult? refusal).Should().BeFalse();

        Data(refusal!).GetProperty("reason").GetString().Should().Be(reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_pixel_of_another_process_than_the_call_names_its_owner(bool ownerRestarted)
    {
        CaptureStore store = new(_probe);
        string id = Remember(store);
        if (ownerRestarted)
        {
            // Asked before any staleness check: the call with the owner will run them.
            _probe.States[TopHandle] = _probe.States[TopHandle] with { ProcessStartTimeUtc = Started.AddHours(1) };
        }

        store.TryResolvePoint(id, BottomProcess, 110, 100, null, out _, out OperationResult? refusal)
            .Should().BeFalse();

        refusal!.Error.Should().Be(
            "capture_point_unowned: the pixel is on a window of process 11, not of process 22: pass " +
            "processId=11 with the same captureId. Nothing was sent.");
        Data(refusal).GetProperty("processId").GetInt32().Should().Be(TopProcess);
    }

    [Fact]
    public void A_window_of_the_call_that_gave_no_pixels_is_not_to_be_targeted_again()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store, topIsFlat: true);

        store.TryResolvePoint(id, TopProcess, 110, 100, null, out _, out OperationResult? refusal).Should().BeFalse();

        refusal!.Error.Should().StartWith("capture_point_unowned: this window of process 11 gave no pixels")
            .And.Contain("call observe_desktop again")
            .And.Contain("captureSource=\"screen\"")
            .And.NotContain("set_target");
        Data(refusal).GetProperty("retryable").GetBoolean().Should().BeTrue();
        Data(refusal).GetProperty("processId").GetInt32().Should().Be(TopProcess);
    }

    [Fact]
    public void A_window_of_another_process_that_gave_no_pixels_is_not_said_to_be_masked()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store, topIsFlat: true);

        store.TryResolvePoint(id, BottomProcess, 110, 100, null, out _, out OperationResult? refusal)
            .Should().BeFalse();

        refusal!.Error.Should().StartWith("capture_point_unowned: this window of process 11 gave no pixels")
            .And.Contain("set_target process 11")
            .And.Contain("captureSource=\"screen\"")
            .And.NotContain("masked window");
        Data(refusal).GetProperty("retryable").GetBoolean().Should().BeTrue();
        Data(refusal).GetProperty("processId").GetInt32().Should().Be(TopProcess);
    }

    [Fact]
    public void A_masked_window_of_the_call_still_has_to_be_targeted()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store, topIsFlat: true, topIsMasked: true);

        store.TryResolvePoint(id, TopProcess, 110, 100, null, out _, out OperationResult? refusal).Should().BeFalse();

        refusal!.Error.Should().Contain("masked window").And.Contain("set_target");
    }

    [Fact]
    public void A_pixel_of_a_flat_window_is_refused_even_over_a_drawn_one()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store, topIsFlat: true);

        bool resolved = store.TryResolvePoint(
            id, BottomProcess, 110, 100, null, out _, out OperationResult? refusal);

        resolved.Should().BeFalse();
        refusal!.Error.Should().StartWith("capture_point_unowned:").And.Contain("set_target");
        Data(refusal).GetProperty("processId").GetInt32().Should().Be(TopProcess);
    }

    [Fact]
    public void A_pixel_on_no_window_is_refused()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store);

        store.TryResolvePoint(id, TopProcess, 900, 500, null, out _, out OperationResult? refusal).Should().BeFalse();

        refusal!.Error.Should().StartWith("capture_point_unowned:");
        Data(refusal).TryGetProperty("processId", out JsonElement owner).Should().BeTrue();
        owner.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void A_pixel_outside_the_monitor_picture_is_out_of_bounds()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store);

        store.TryResolvePoint(id, TopProcess, 960, 0, null, out _, out OperationResult? refusal).Should().BeFalse();

        refusal!.Error.Should().StartWith("point_out_of_bounds:");
    }

    private static string Remember(CaptureStore store, bool topIsFlat = false, bool topIsMasked = false) =>
        store.AddMonitor(new MonitorCapture(Monitor, 960, 540,
        [
            new CapturedWindow(new WindowIdentity(TopProcess, TopHandle, Top), Top, topIsFlat, topIsMasked),
            new CapturedWindow(new WindowIdentity(BottomProcess, BottomHandle, Bottom), Bottom, Flat: false),
        ]));

    private static JsonElement Data(OperationResult result) => JsonSerializer.SerializeToElement(result.Data);

    private sealed class FakeProbe : ICaptureWindowProbe
    {
        public Dictionary<long, CaptureWindowState> States { get; } = new();

        public CaptureWindowState? Read(long handle) => States.GetValueOrDefault(handle);
    }
}
