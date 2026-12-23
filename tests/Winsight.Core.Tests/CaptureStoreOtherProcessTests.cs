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

/// <summary>A window capture used for the wrong process names the right one.</summary>
public sealed class CaptureStoreOtherProcessTests
{
    private const int OwnerProcess = 11;
    private const int OtherProcess = 22;
    private const long Handle = 0x1;

    private static readonly DateTime Started = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly WindowBounds Bounds = new(100, 50, 800, 600);

    private readonly FakeProbe _probe = new() { State = new CaptureWindowState(OwnerProcess, Started, Bounds, "Top") };

    [Fact]
    public void Only_the_requested_process_differing_gives_the_owner_instead_of_a_new_capture()
    {
        OperationResult refusal = Refused();

        refusal.Error.Should().Be(
            "capture_stale: the pixel is on a window of process 11, not of process 22: pass processId=11 " +
            "with the same captureId. Nothing was sent.");
        Data(refusal).GetProperty("reason").GetString().Should().Be("process_changed");
        Data(refusal).GetProperty("processId").GetInt32().Should().Be(OwnerProcess);
    }

    [Fact]
    public void A_window_that_also_changed_still_asks_for_a_new_capture()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store);
        _probe.State = _probe.State! with { Bounds = Bounds with { Width = 500 } };

        store.TryResolvePoint(id, OtherProcess, 1, 1, null, out _, out OperationResult? refusal).Should().BeFalse();

        refusal!.Error.Should().Contain("Capture again");
        Data(refusal).TryGetProperty("processId", out _).Should().BeFalse();
    }

    private OperationResult Refused()
    {
        CaptureStore store = new(_probe);
        string id = Remember(store);
        store.TryResolvePoint(id, OtherProcess, 1, 1, null, out _, out OperationResult? refusal).Should().BeFalse();
        return refusal!;
    }

    private static string Remember(CaptureStore store) =>
        store.Add(new ScreenshotResult(
            "unused", 200, 100, Started,
            new WindowIdentity(OwnerProcess, Handle, Bounds), Region: new WindowRegion(10, 20, 200, 100)));

    private static JsonElement Data(OperationResult result) => JsonSerializer.SerializeToElement(result.Data);

    private sealed class FakeProbe : ICaptureWindowProbe
    {
        public CaptureWindowState? State { get; set; }

        public CaptureWindowState? Read(long handle) => State;
    }
}
