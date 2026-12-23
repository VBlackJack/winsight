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
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

[McpServerToolType]
public static class CaptureScreenshotTool
{
    private const string ScreenshotPrefix = "screenshot-";
    private const string MediaTypePng = "image/png";

    [McpServerTool(Name = "capture_screenshot", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Capture a PNG screenshot of the target process's topmost visible window that is not a " +
                 "transient overlay (an open tooltip or menu is skipped), its main window when mainWindow=true, " +
                 "or the first visible window whose title contains windowTitle. " +
                 "With captureSource='window' (default), uses PrintWindow with PW_RENDERFULLCONTENT on the " +
                 "single HWND (separate top-level popups such as menus, dropdowns, and tooltips do not appear). " +
                 "With captureSource='screen', captures the DWM-composited desktop rectangle matching the target " +
                 "window bounds so floating popups over the window appear while keeping window-relative coordinates " +
                 "for click_point; refuses if the target window is not visible or is occluded by another process " +
                 "window unless allowOccluded=true; the invisible resize border of the window is left transparent " +
                 "(only the visible frame is copied, to its window-relative offset). " +
                 "Use windowTitle to target modal dialogs, popups, and secondary windows. " +
                 "To save tokens, scale and region shrink the image; its pixels are then not window " +
                 "coordinates: pass the returned captureId to click_point, hover_point or scroll_point. " +
                 "If outputPath is omitted, the file is written under WINSIGHT_OUTPUT_DIR " +
                 "(default %TEMP%\\winsight) with a timestamped name. " +
                 "Returns a text block with the OperationResult JSON (success/error; on success, data " +
                 "carries { path, width, height, capturedAtUtc, window, captureSource, warning?, scale?, region?, captureId?, hint? }; warning starts with region_uniform " +
                 "when the capture is a single color: check the application, for example a stale session, " +
                 "before concluding nothing is displayed) and, unless includeImage=false, " +
                 "the captured PNG as an inline image so you can see the UI directly without reading the file.")]
    public static CallToolResult CaptureScreenshot(
        WindowCapture capture,
        SessionTarget target,
        [Description("Optional absolute output path ending in .png; an existing file that is not a PNG " +
                     "is not overwritten. Defaults to a timestamped file under WINSIGHT_OUTPUT_DIR " +
                     "(default %TEMP%\\winsight).")]
        string? outputPath = null,
        [Description("Optional case-insensitive substring of the target window title. " +
                     "Use this to capture modal dialogs, popups, or secondary windows.")]
        string? windowTitle = null,
        [Description("Attach the captured PNG as an inline image (default true). Set false to return " +
                     "only the JSON path when the bytes are not needed.")]
        bool includeImage = true,
        [Description("Capture the process main window even when a dialog or overlay is on top of it. " +
                     "Ignored when windowTitle is set.")]
        bool mainWindow = false,
        [Description("Capture source: 'window' (default, PrintWindow on one HWND) or 'screen' " +
                     "(DWM-composited desktop rectangle of the target window bounds, showing popups/menus/tooltips).")]
        string captureSource = CaptureSourceParser.WindowName,
        [Description("When captureSource='screen', allow capturing even when another process window " +
                     "occludes the target window (default false). Minimized or invisible targets are still refused.")]
        bool allowOccluded = false,
        [Description("Target process id (from list_windows). Optional; falls back to the session default set by set_target.")]
        int? processId = null,
        [Description("Image scale, 0.1 to 1 (default 1).")]
        double scale = CaptureImage.FullScale,
        [Description("Optional area { x, y, width, height } of the window, in window pixels. Default: the whole window.")]
        WindowRegion? region = null,
        CaptureStore? captures = null)
    {
        return ToolSafety.SafeInvokeContent(() =>
        {
            if (!CaptureSourceParser.TryParse(captureSource, out CaptureSource parsedSource, out string? sourceError))
            {
                return new CallToolResult
                {
                    IsError = true,
                    Content =
                    {
                        new TextContentBlock
                        {
                            Text = JsonSerializer.Serialize(
                                OperationResult.Failure(sourceError!), JsonOptions.Default),
                        },
                    },
                };
            }
            if (CaptureImage.ValidateScale(scale) is { } scaleError)
            {
                return new CallToolResult
                {
                    IsError = true,
                    Content =
                    {
                        new TextContentBlock
                        {
                            Text = JsonSerializer.Serialize(
                                OperationResult.Failure(scaleError), JsonOptions.Default),
                        },
                    },
                };
            }
            if (ToolAccessPolicy.OccludedCaptureRefusal(parsedSource, allowOccluded) is { } occludedRefusal)
            {
                return new CallToolResult
                {
                    IsError = true,
                    Content =
                    {
                        new TextContentBlock
                        {
                            Text = JsonSerializer.Serialize(
                                AgentFailure.TargetRefused(occludedRefusal), JsonOptions.Default),
                        },
                    },
                };
            }
            if (!target.TryResolve(processId, out int pid, out string targetError))
            {
                return new CallToolResult
                {
                    IsError = true,
                    Content =
                    {
                        new TextContentBlock
                        {
                            Text = JsonSerializer.Serialize(
                                AgentFailure.TargetRefused(targetError), JsonOptions.Default),
                        },
                    },
                };
            }
            if (StopRefusalFor(outputPath) is { } stopRefusal)
            {
                return stopRefusal;
            }
            var resolvedPath = string.IsNullOrWhiteSpace(outputPath)
                ? ScreenshotOutput.BuildTimestampedPath(ScreenshotPrefix)
                : outputPath;
            ScreenshotResult screenshot;
            try
            {
                screenshot = capture.Capture(
                    pid,
                    resolvedPath,
                    windowTitle,
                    mainWindow,
                    parsedSource,
                    allowOccluded,
                    region,
                    scale,
                    // Asked again: the person may have stopped Winsight during the capture.
                    beforeWrite: () =>
                    {
                        if (StopRefusalFor(outputPath) is { } late)
                        {
                            throw new StoppedBeforeWriteException(late);
                        }
                    });
            }
            catch (StoppedBeforeWriteException stopped)
            {
                return stopped.Refusal;
            }
            screenshot = Remember(screenshot, captures);
            string json = JsonSerializer.Serialize(OperationResult.OkWith(screenshot), JsonOptions.Default);

            CallToolResult result = new()
            {
                Content = { new TextContentBlock { Text = json } },
            };
            if (includeImage)
            {
                byte[] bytes = File.ReadAllBytes(screenshot.Path);
                result.Content.Add(ImageContentBlock.FromBytes(bytes, MediaTypePng));
            }
            return result;
        });
    }

    // A saved image, a visual baseline for one, is not replaced while the person has stopped Winsight.
    // Under the baseline directory even a new file is refused: a later comparison would trust it.
    private static CallToolResult? StopRefusalFor(string? outputPath) =>
        !string.IsNullOrWhiteSpace(outputPath) &&
        (File.Exists(outputPath) || CompareVisualBaselineTool.IsUnderBaselineDirectory(outputPath))
            ? CompareVisualBaselineTool.RefuseWhenStopped()
            : null;

    // Carries the refusal out of the capture, past its write.
    private sealed class StoppedBeforeWriteException(CallToolResult refusal) : Exception
    {
        public CallToolResult Refusal { get; } = refusal;
    }

    internal static ScreenshotResult Remember(ScreenshotResult screenshot, CaptureStore? captures) =>
        CaptureStore.Remember(screenshot, captures);
}
