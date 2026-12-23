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
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Desktop;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

/// <summary>What the host allows observe_desktop to reveal.</summary>
internal enum DesktopCaptureLock
{
    /// <summary>Private by default; a call may ask for the other windows.</summary>
    Default,

    /// <summary>No call may reveal the other windows.</summary>
    Masked,

    /// <summary>No image and no title.</summary>
    Off,
}

/// <summary>The host state one observe_desktop call runs under; tests replace it.</summary>
internal sealed record DesktopHost(string? CaptureSetting, bool Locked, Action<string> Warn);

[McpServerToolType]
[SupportedOSPlatform("windows")]
public static class ObserveDesktopTool
{
    internal const string CaptureVariable = "WINSIGHT_DESKTOP_CAPTURE";
    private const string MaskedSetting = "masked";
    private const string OffSetting = "off";
    private const string PolicyDeniedCode = "policy_denied";
    private const string DesktopChangedCode = "desktop_changed";
    private const string CoordinateSpace = "screen";
    private const string MediaTypePng = "image/png";
    private const double BaseDpi = 96;
    private const string LockedWarning =
        "The Windows session is locked: windows are listed but no image is taken. Unlock the desktop.";
    private const string StretchedWarning =
        " window(s) not drawn: Windows stretches them to the scale of their monitor, so a click computed " +
        "from the picture would miss. Use observe_scene, or capture_screenshot with captureSource=\"screen\".";

    private static int _warned;

    [McpServerTool(Name = "observe_desktop", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("See the whole desktop: every monitor and the windows on them. data.monitors lists index " +
                 "(1 is the primary, then left to right, top to bottom), primary, bounds, workArea and scale (DPI/96); " +
                 "all rectangles are physical pixels of the virtual desktop (coordinateSpace=screen, may be negative). " +
                 "data.windows lists, topmost first, the visible windows that are not tool windows: windowHandle, " +
                 "processId, processName, className, title, state (normal|minimized|maximized), monitor (omitted when " +
                 "minimized), bounds, foreground and occluded. occluded=true means that on every monitor the window " +
                 "reaches, one window above covers its whole visible part there; a cover made of several windows " +
                 "on the same monitor is not detected. Titles of processes other than " +
                 "the session target are withheld (titleWithheld=true) unless includeOtherWindows=true. " +
                 "ApplicationFrameHost shows several packaged applications: after launch_app only the " +
                 "launched window counts as the target, after set_target every one of them does. " +
                 "includeImage=true adds a PNG of one monitor, never written to disk. By default it is composed from " +
                 "the windows: only the session target's are drawn, every other window is a flat gray rectangle, so " +
                 "nothing else is read. includeOtherWindows=true draws the others too (a plain screen copy, or a " +
                 "composition of the permitted processes when a process list is set). data.image carries monitor, " +
                 "width, height, source (composed|screen), maskedWindows, captureId and hint: pass captureId with " +
                 "image x and y to click_point, hover_point or scroll_point for the process owning the window there; " +
                 "in a composed picture, a window that does not respond, cannot be printed or is stretched by " +
                 "Windows to its monitor's scale is flat too. " +
                 "capture_point_unowned refuses a flat or empty pixel, and a pixel on a window of another process " +
                 "than the call's (data.processId names the owner). " +
                 "The host can forbid other windows or the image with WINSIGHT_DESKTOP_CAPTURE (policy_denied).")]
    public static CallToolResult ObserveDesktop(
        DesktopObserver desktop,
        SessionTarget target,
        [Description("Monitor index to picture, from data.monitors. Default: 1, the primary.")]
        int? monitor = null,
        [Description("Attach a PNG of the monitor (default false).")]
        bool includeImage = false,
        [Description("Return every window's title and draw every permitted window (default false). Use it only " +
                     "when the session target is not enough, since it exposes unrelated documents and messages.")]
        bool includeOtherWindows = false,
        [Description("Image scale, 0.1 to 1. Default: the long edge is at most 1568 px; never above 2576 px.")]
        double? scale = null,
        CaptureStore? captures = null)
    {
        DesktopHost host = new(
            Environment.GetEnvironmentVariable(CaptureVariable),
            // The lock itself: an input refusal can have other reasons than a locked session.
            UserActivityMonitor.ReadSessionLocked() == true,
            WarnOnce);
        return Observe(desktop, target, host, monitor, includeImage, includeOtherWindows, scale, captures);
    }

    internal static CallToolResult Observe(
        DesktopObserver desktop,
        SessionTarget target,
        DesktopHost host,
        int? monitor = null,
        bool includeImage = false,
        bool includeOtherWindows = false,
        double? scale = null,
        CaptureStore? captures = null) =>
        ToolSafety.SafeInvokeContent(
            () =>
            {
                DesktopCaptureLock hostLock = ParseLock(host.CaptureSetting, host.Warn);
                if (Refusal(hostLock, includeImage, includeOtherWindows) is { } refusal)
                {
                    return Failure(refusal);
                }
                if (scale is double requested && CaptureImage.ValidateScale(requested) is { } scaleError)
                {
                    return Failure(InvalidArguments(scaleError));
                }
                IReadOnlyList<MonitorReading> monitors = desktop.ReadMonitors();
                int index = monitor ?? 1;
                if (index < 1 || index > monitors.Count)
                {
                    return Failure(InvalidArguments(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Unknown monitor {index}. Valid monitor indexes: {string.Join(", ", Enumerable.Range(1, monitors.Count))}.")));
                }

                Func<int, bool> mayRead = AllowedByPolicy();
                TargetEntry? current = target.Current;
                List<object> windows = Inventory(
                    desktop.ReadWindows(), monitors, current, hostLock, includeOtherWindows, mayRead);
                DesktopImage? image = null;
                if (includeImage && !host.Locked)
                {
                    DesktopImageRequest request = new(
                        ImageMode(includeOtherWindows), mayRead, current?.ProcessId, scale,
                        window => current?.Shows(window.ProcessId, window.Handle) == true);
                    image = desktop.Capture(monitors[index - 1], request);
                    if (image is null)
                    {
                        return Failure(OperationResult.FailureWith(
                            $"{DesktopChangedCode}: windows kept moving while the screen was copied. " +
                            "Call observe_desktop again.",
                            new { code = DesktopChangedCode, retryable = true }));
                    }
                }
                return Success(monitors, windows, host.Locked, index, image, captures);
            },
            nameof(ObserveDesktop));

    internal static DesktopCaptureLock ParseLock(string? setting, Action<string> warn)
    {
        if (setting is null)
        {
            return DesktopCaptureLock.Default;
        }
        string value = setting.Trim();
        if (string.Equals(value, OffSetting, StringComparison.OrdinalIgnoreCase))
        {
            return DesktopCaptureLock.Off;
        }
        if (!string.Equals(value, MaskedSetting, StringComparison.OrdinalIgnoreCase))
        {
            warn($"[winsight] {CaptureVariable} is neither '{MaskedSetting}' nor '{OffSetting}': " +
                 $"applying '{MaskedSetting}'.");
        }
        return DesktopCaptureLock.Masked;
    }

    private static void WarnOnce(string message)
    {
        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            Console.Error.WriteLine(message);
        }
    }

    private static OperationResult? Refusal(DesktopCaptureLock hostLock, bool includeImage, bool includeOtherWindows)
    {
        string? reason = hostLock switch
        {
            DesktopCaptureLock.Off when includeImage => $"the host forbids desktop images ({CaptureVariable}={OffSetting})",
            DesktopCaptureLock.Off or DesktopCaptureLock.Masked when includeOtherWindows =>
                $"the host forbids revealing other windows ({CaptureVariable})",
            _ => null,
        };
        return reason is null
            ? null
            : OperationResult.FailureWith(
                $"{PolicyDeniedCode}: {reason}.", new { code = PolicyDeniedCode, retryable = false });
    }

    private static OperationResult InvalidArguments(string message) =>
        OperationResult.FailureWith(message, new { code = FailureClassifier.InvalidArgumentsCode });

    private static DesktopImageMode ImageMode(bool includeOtherWindows) =>
        !includeOtherWindows ? DesktopImageMode.TargetOnly
        : ToolAccessPolicy.HasProcessLists ? DesktopImageMode.Permitted
        : DesktopImageMode.Screen;

    // A title is content of its process, so the process lists cover it.
    private static Func<int, bool> AllowedByPolicy()
    {
        Dictionary<int, bool> known = new();
        return processId => known.TryGetValue(processId, out bool allowed)
            ? allowed
            : known[processId] = ToolAccessPolicy.TryAuthorizeProcess(processId, out _);
    }

    private static List<object> Inventory(
        IReadOnlyList<WindowReading> readings,
        IReadOnlyList<MonitorReading> monitors,
        TargetEntry? target,
        DesktopCaptureLock hostLock,
        bool includeOtherWindows,
        Func<int, bool> mayRead)
    {
        List<int> listed = Enumerable.Range(0, readings.Count)
            .Where(position => DesktopLayout.IsListed(readings[position]))
            .ToList();
        // The title rule of list_windows; with the image off no title leaves at all.
        IReadOnlyList<ListedWindow> titled = WindowListProjection.Project(
            listed.Select(position => Describe(readings[position])),
            target?.ProcessId,
            includeOtherWindows,
            hostLock == DesktopCaptureLock.Off ? _ => false : mayRead,
            window => target?.Shows(window.ProcessId, window.WindowHandle) == true,
            window => ToolAccessPolicy.IsFrameTitleHidden(window.ProcessName, window.WindowHandle));
        return listed
            .Select((position, row) =>
            {
                WindowReading window = readings[position];
                return (object)new
                {
                    windowHandle = window.Handle,
                    window.ProcessId,
                    window.ProcessName,
                    title = titled[row].TitleWithheld ? null : titled[row].Title,
                    titleWithheld = titled[row].TitleWithheld ? true : (bool?)null,
                    state = DesktopLayout.State(window),
                    monitor = DesktopLayout.MonitorOf(window, monitors),
                    window.Bounds,
                    foreground = window.IsForeground,
                    occluded = DesktopLayout.IsOccluded(readings, position, monitors),
                    window.ClassName,
                };
            })
            .ToList();
    }

    private static WindowDescriptor Describe(WindowReading window) => new(
        window.ProcessId,
        window.Handle,
        window.Title,
        window.ProcessName,
        window.IsForeground,
        window.Bounds.Left,
        window.Bounds.Top,
        window.Bounds.Width,
        window.Bounds.Height,
        ClassName: window.ClassName);

    private static CallToolResult Success(
        IReadOnlyList<MonitorReading> monitors,
        IReadOnlyList<object> windows,
        bool locked,
        int monitorIndex,
        DesktopImage? image,
        CaptureStore? captures)
    {
        object data = new
        {
            coordinateSpace = CoordinateSpace,
            monitors = monitors.Select((reading, position) => new
            {
                index = position + 1,
                reading.Primary,
                reading.Bounds,
                reading.WorkArea,
                scale = reading.Dpi / BaseDpi,
            }),
            windows,
            session = new { locked },
            image = image is null
                ? null
                : new
                {
                    monitor = monitorIndex,
                    width = image.Capture.ImageWidth,
                    height = image.Capture.ImageHeight,
                    source = image.Source,
                    maskedWindows = image.MaskedWindows,
                    captureId = captures?.AddMonitor(image.Capture),
                    hint = captures is null ? null : CaptureStore.MonitorHint,
                },
            warning = locked ? LockedWarning : StretchWarning(image),
        };
        CallToolResult result = Content(OperationResult.OkWith(data), isError: false);
        if (image is not null)
        {
            result.Content.Add(ImageContentBlock.FromBytes(image.Png, MediaTypePng));
        }
        return result;
    }

    // A count only: a title here would name a window the picture does not show.
    private static string? StretchWarning(DesktopImage? image) =>
        image is { StretchedWindows: > 0 }
            ? image.StretchedWindows.ToString(CultureInfo.InvariantCulture) + StretchedWarning
            : null;

    private static CallToolResult Failure(OperationResult failure) => Content(failure, isError: true);

    private static CallToolResult Content(OperationResult result, bool isError) => new()
    {
        IsError = isError,
        Content = { new TextContentBlock { Text = JsonSerializer.Serialize(result, JsonOptions.Default) } },
    };
}
