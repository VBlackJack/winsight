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

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Desktop;
using Winsight.Core.Modules.ManagedState;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.E2E;

/// <summary>
/// observe_desktop lists the sample window, pictures its monitor, and a pixel of
/// that picture clicks the button seen there.
/// </summary>
[Trait("Category", "E2E")]
[SupportedOSPlatform("windows")]
public class ObserveDesktopScenarioTests
{
    private const string CounterTypeName = "Winsight.Samples.SimpleCounter.ViewModels.CounterViewModel";
    private const string CounterFieldName = "_internalCount";
    private const string IncrementButtonId = "IncrementButton";
    private const string ReadyLabelId = "CountLabel";
    private const int UiFlushDelayMs = 250;

    [Fact]
    public void The_sample_window_is_listed_pictured_and_clicked_through_the_monitor_capture()
    {
        ProcessDpiAwareness.TryEnablePerMonitorV2();
        string executablePath = SampleAppLocator.ResolveExecutablePath();
        File.Exists(executablePath).Should().BeTrue(
            $"the sample app must be built before running E2E tests (looked at: {executablePath})");

        using Process process = Process.Start(new ProcessStartInfo(executablePath) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Failed to start sample app.");

        try
        {
            OperationResult appeared = new ElementWaiter().Wait(
                process.Id, new ElementLocator(AutomationId: ReadyLabelId), WaitCondition.Exists,
                cancellationToken: TestContext.Current.CancellationToken);
            appeared.Success.Should().BeTrue(appeared.Error);
            OperationResult buttonState = new ElementStateReader().Read(
                process.Id, new ElementLocator(AutomationId: IncrementButtonId));
            buttonState.Success.Should().BeTrue(buttonState.Error);
            ElementState button = (ElementState)buttonState.Data!;
            SessionTarget target = new();
            target.Set(process.Id);
            DesktopObserver desktop = new();

            using JsonDocument inventory = Parse(ObserveDesktopTool.ObserveDesktop(desktop, target));
            JsonElement data = inventory.RootElement.GetProperty("data");
            data.GetProperty("monitors").GetArrayLength().Should().BeGreaterThan(0);
            JsonElement window = data.GetProperty("windows").EnumerateArray()
                .First(listed => listed.GetProperty("processId").GetInt32() == process.Id);
            window.GetProperty("state").GetString().Should().Be(DesktopLayout.NormalState);
            int monitor = window.GetProperty("monitor").GetInt32();
            JsonElement bounds = data.GetProperty("monitors")[monitor - 1].GetProperty("bounds");

            CaptureStore captures = new();
            CallToolResult picture = ObserveDesktopTool.ObserveDesktop(
                desktop, target, monitor, includeImage: true, captures: captures);
            picture.Content.OfType<ImageContentBlock>().Should().ContainSingle();
            using JsonDocument pictured = Parse(picture);
            JsonElement image = pictured.RootElement.GetProperty("data").GetProperty("image");
            int imageX = (button.X + button.Width / 2 - bounds.GetProperty("left").GetInt32()) *
                image.GetProperty("width").GetInt32() / bounds.GetProperty("width").GetInt32();
            int imageY = (button.Y + button.Height / 2 - bounds.GetProperty("top").GetInt32()) *
                image.GetProperty("height").GetInt32() / bounds.GetProperty("height").GetInt32();

            string click = InvokeActionTool.ClickPoint(
                new ActionInvoker(), target, imageX, imageY, focusWindow: true,
                captureId: image.GetProperty("captureId").GetString(), captures: captures);

            using JsonDocument clicked = JsonDocument.Parse(click);
            clicked.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(click);
            // Allow the UI thread to flush the binding update before reading state.
            Thread.Sleep(UiFlushDelayMs);
            OperationResult state = new ManagedStateReader().Read(process.Id, CounterTypeName, CounterFieldName);
            state.Success.Should().BeTrue(state.Error);
            state.Data.Should().Be(1);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static JsonDocument Parse(CallToolResult result) =>
        JsonDocument.Parse(result.Content.OfType<TextContentBlock>().First().Text);
}
