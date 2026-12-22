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
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.ManagedState;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.E2E;

/// <summary>
/// A pixel read on a half-size capture, sent back to click_point with the
/// captureId, must land on the control seen there.
/// </summary>
[Trait("Category", "E2E")]
public class ScaledCaptureScenarioTests
{
    private const string CounterTypeName = "Winsight.Samples.SimpleCounter.ViewModels.CounterViewModel";
    private const string CounterFieldName = "_internalCount";
    private const string IncrementButtonId = "IncrementButton";
    private const string ReadyLabelId = "CountLabel";
    private const double Scale = 0.5;

    [Fact]
    public void A_pixel_of_a_scaled_capture_clicks_the_button_seen_there()
    {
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

            CaptureStore captures = new();
            CallToolResult capture = CaptureScreenshotTool.CaptureScreenshot(
                new WindowCapture(), new SessionTarget(), includeImage: false, processId: process.Id,
                scale: Scale, captures: captures);
            using JsonDocument document = JsonDocument.Parse(capture.Content.OfType<TextContentBlock>().First().Text);
            JsonElement data = document.RootElement.GetProperty("data");
            string captureId = data.GetProperty("captureId").GetString()!;
            JsonElement bounds = data.GetProperty("window").GetProperty("bounds");
            int imageX = (button.X + button.Width / 2 - bounds.GetProperty("left").GetInt32()) *
                data.GetProperty("width").GetInt32() / bounds.GetProperty("width").GetInt32();
            int imageY = (button.Y + button.Height / 2 - bounds.GetProperty("top").GetInt32()) *
                data.GetProperty("height").GetInt32() / bounds.GetProperty("height").GetInt32();

            string click = InvokeActionTool.ClickPoint(
                new ActionInvoker(), new SessionTarget(), imageX, imageY, focusWindow: true,
                processId: process.Id, captureId: captureId, captures: captures);

            using JsonDocument clicked = JsonDocument.Parse(click);
            clicked.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(click);
            // The same pixel, sent through a batch.
            StepRunner runner = new(
                new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), new WindowCapture(), captures);
            BatchResult batch = runner.Run(
                [new BatchStep("click_point", X: imageX, Y: imageY, FocusWindow: true, CaptureId: captureId)],
                process.Id, stopOnError: true, cancellationToken: TestContext.Current.CancellationToken);
            batch.Success.Should().BeTrue(batch.Steps[0].Error);

            // Allow the UI thread to flush the binding update before reading state.
            Thread.Sleep(250);
            OperationResult state = new ManagedStateReader().Read(process.Id, CounterTypeName, CounterFieldName);
            state.Success.Should().BeTrue(state.Error);
            state.Data.Should().Be(2);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
