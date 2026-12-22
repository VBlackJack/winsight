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
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Orchestration;
using Winsight.Mcp.Serialization;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

[SupportedOSPlatform("windows")]
public sealed class CaptureIdToolTests
{
    private const int ProcessId = 4321;
    private const long Handle = 0x1234;

    private static readonly WindowBounds Bounds = new(100, 50, 800, 600);

    [Fact]
    public void A_full_size_capture_keeps_its_result_fields()
    {
        ScreenshotResult full = new("shot.png", 800, 600, DateTime.UnixEpoch, Window());

        ScreenshotResult remembered = CaptureScreenshotTool.Remember(full, Store());

        JsonElement data = JsonSerializer.SerializeToElement(remembered, JsonOptions.Default);
        data.EnumerateObject().Select(property => property.Name).Should()
            .Equal("path", "width", "height", "capturedAtUtc", "window", "captureSource");
    }

    [Fact]
    public void A_scaled_capture_carries_an_id_that_resolves_and_says_to_pass_it()
    {
        CaptureStore store = Store();

        ScreenshotResult remembered = CaptureScreenshotTool.Remember(Scaled(), store);

        remembered.CaptureId.Should().NotBeNullOrEmpty();
        remembered.Hint.Should().Contain("captureId");
        store.TryResolvePoint(remembered.CaptureId!, ProcessId, 0, 0, null, out _, out _).Should().BeTrue();
    }

    [Fact]
    public void Image_pixels_become_window_coordinates_on_the_captured_window()
    {
        CaptureStore store = Store();
        string id = store.Add(Scaled());
        int x = 100;
        int y = 50;

        OperationResult? refusal = InvokeActionTool.ApplyCapture(
            id, store, ProcessId, windowRelative: true, windowTitle: null, ref x, ref y, out WindowIdentity? window);

        refusal.Should().BeNull();
        (x, y).Should().Be((201, 101));
        window.Should().Be(Window());
    }

    [Fact]
    public void Without_a_capture_id_the_point_is_left_alone()
    {
        int x = 100;
        int y = 50;

        OperationResult? refusal = InvokeActionTool.ApplyCapture(
            null, Store(), ProcessId, windowRelative: false, windowTitle: null, ref x, ref y, out WindowIdentity? window);

        refusal.Should().BeNull();
        (x, y).Should().Be((100, 50));
        window.Should().BeNull();
    }

    [Fact]
    public void A_capture_id_with_screen_coordinates_is_refused()
    {
        CaptureStore store = Store();
        string id = store.Add(Scaled());
        int x = 1;
        int y = 1;

        OperationResult? refusal = InvokeActionTool.ApplyCapture(
            id, store, ProcessId, windowRelative: false, windowTitle: null, ref x, ref y, out _);

        refusal!.Error.Should().Contain("coordinateSpace=screen");
        (x, y).Should().Be((1, 1));
    }

    [Theory]
    [InlineData("click_point")]
    [InlineData("hover_point")]
    [InlineData("scroll_point")]
    public async Task A_point_tool_refuses_an_unknown_capture_id_without_sending_anything(string tool)
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        string delta = tool == "scroll_point" ? ",\"delta\":1" : string.Empty;

        CallToolResult result = await server.CallAsync(
            tool,
            $"{{\"x\":1,\"y\":1,\"captureId\":\"nope\",\"processId\":{ProcessId}{delta}}}");

        using JsonDocument document = JsonDocument.Parse(result.Content.OfType<TextContentBlock>().First().Text);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
        document.RootElement.GetProperty("data").GetProperty("code").GetString().Should().Be("capture_unknown");
    }

    [Theory]
    [InlineData("click_point", "captureId")]
    [InlineData("hover_point", "captureId")]
    [InlineData("scroll_point", "captureId")]
    [InlineData("capture_screenshot", "scale")]
    [InlineData("capture_screenshot", "region")]
    public async Task The_schema_offers_the_new_parameter_and_not_the_store(string tool, string parameter)
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        McpClientTool declared = (await server.Client.ListToolsAsync(
            cancellationToken: TestContext.Current.CancellationToken)).Single(t => t.Name == tool);

        JsonElement properties = declared.ProtocolTool.InputSchema.GetProperty("properties");
        properties.TryGetProperty(parameter, out _).Should().BeTrue();
        properties.TryGetProperty("captures", out _).Should().BeFalse();
    }

    [Fact]
    public void The_capture_store_is_one_per_server()
    {
        ServiceCollection services = new();
        Program.RegisterServices(services);

        services.Should().ContainSingle(service => service.ServiceType == typeof(CaptureStore))
            .Which.Lifetime.Should().Be(ServiceLifetime.Singleton);
    }

    [Fact]
    public void The_hosted_step_runner_reads_the_hosted_capture_store()
    {
        ServiceCollection services = new();
        services.AddLogging();
        Program.RegisterServices(services);
        using ServiceProvider provider = services.BuildServiceProvider();
        // No such window: a runner holding this store finds the id and calls it stale.
        string id = provider.GetRequiredService<CaptureStore>().Add(Scaled());

        BatchResult result = provider.GetRequiredService<StepRunner>().Run(
            [new BatchStep("click_point", ProcessId: ProcessId, X: 1, Y: 1, CaptureId: id)],
            defaultProcessId: null, stopOnError: true, dryRun: true,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Steps[0].Error.Should().StartWith("capture_stale:");
    }

    [Fact]
    public void A_scale_outside_the_range_is_refused_before_any_capture()
    {
        CallToolResult result = CaptureScreenshotTool.CaptureScreenshot(
            new WindowCapture(), new SessionTarget(), processId: ProcessId, scale: 2);

        result.IsError.Should().BeTrue();
        result.Content.OfType<TextContentBlock>().First().Text.Should().Contain("scale must be between");
    }

    private static CaptureStore Store() => new(new FakeProbe());

    private static WindowIdentity Window() => new(ProcessId, Handle, Bounds);

    // The whole 800x600 window shown as a 400x300 image.
    private static ScreenshotResult Scaled() => new(
        "shot.png", 400, 300, DateTime.UnixEpoch, Window(),
        Scale: 0.5, Region: new WindowRegion(0, 0, 800, 600));

    private sealed class FakeProbe : ICaptureWindowProbe
    {
        public CaptureWindowState? Read(long handle) => new(ProcessId, DateTime.UnixEpoch, Bounds, "Sample");
    }
}
