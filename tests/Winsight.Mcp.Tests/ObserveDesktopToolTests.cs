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

using System.Drawing;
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

[SupportedOSPlatform("windows")]
public sealed class ObserveDesktopToolTests : IDisposable
{
    private const long TargetHandle = 0x10;
    private const long OtherHandle = 0x20;
    private const int AbsentProcess = 999_999;
    private const string TargetTitle = "Invoices";
    private const string OtherTitle = "Private chat";

    // A pixel inside both windows, and one only inside the target.
    private static readonly Point Overlap = new(250, 200);
    private static readonly Point TargetOnly = new(120, 120);

    private static readonly Color FlatFill = Color.FromArgb(96, 96, 96);

    private static readonly string[] PolicyVariables =
    [
        ToolAccessPolicy.AllowedProcessIdsVariable,
        ToolAccessPolicy.AllowedProcessNamesVariable,
        ToolAccessPolicy.DeniedProcessNamesVariable,
    ];

    private readonly Dictionary<string, string?> _saved = PolicyVariables.ToDictionary(
        name => name, Environment.GetEnvironmentVariable);

    private readonly FakeDesktopReader _reader = new();
    private readonly FakeDesktopPainter _painter = new();
    private readonly SessionTarget _target = new();
    private readonly List<string> _warnings = new();

    // The session target is this process: a process list can only permit a live one.
    private static int TargetProcess => Environment.ProcessId;

    public ObserveDesktopToolTests()
    {
        foreach (string name in PolicyVariables)
        {
            Environment.SetEnvironmentVariable(name, null);
        }
        _target.Set(TargetProcess);
        _reader.Windows.Add(Window(OtherHandle, AbsentProcess, "chat", OtherTitle, new(200, 150, 300, 200)));
        _reader.Windows.Add(Window(TargetHandle, TargetProcess, "app", TargetTitle, new(100, 100, 300, 200)));
    }

    public void Dispose()
    {
        foreach ((string name, string? value) in _saved)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    [Fact]
    public void The_default_image_draws_only_the_target_and_a_window_above_covers_it()
    {
        CallToolResult result = Observe(includeImage: true);

        _painter.Printed.Should().Equal(TargetHandle);
        _painter.ScreenCopies.Should().Be(0);
        Pixel(result, TargetOnly).Should().Be(FakeDesktopPainter.WindowColor);
        Pixel(result, Overlap).Should().Be(FlatFill);
        JsonElement image = Data(result).GetProperty("image");
        image.GetProperty("source").GetString().Should().Be("composed");
        image.GetProperty("maskedWindows").GetInt32().Should().Be(1);
        image.GetProperty("width").GetInt32().Should().Be(800);
        image.GetProperty("monitor").GetInt32().Should().Be(1);
    }

    [Fact]
    public void Without_a_target_every_window_is_flat()
    {
        _target.Clear();

        CallToolResult result = Observe(includeImage: true);

        _painter.Printed.Should().BeEmpty();
        _painter.ScreenCopies.Should().Be(0);
        Data(result).GetProperty("image").GetProperty("maskedWindows").GetInt32().Should().Be(2);
    }

    [Fact]
    public void A_refused_window_stays_flat_on_reveal_and_the_screen_is_never_copied()
    {
        Environment.SetEnvironmentVariable(
            ToolAccessPolicy.AllowedProcessIdsVariable, TargetProcess.ToString(
                System.Globalization.CultureInfo.InvariantCulture));

        CallToolResult result = Observe(includeImage: true, includeOtherWindows: true);

        _painter.ScreenCopies.Should().Be(0);
        _painter.Printed.Should().Equal(TargetHandle);
        Data(result).GetProperty("image").GetProperty("source").GetString().Should().Be("composed");
        Listed(result, OtherHandle).TryGetProperty("title", out _).Should().BeFalse();
        Listed(result, OtherHandle).GetProperty("titleWithheld").GetBoolean().Should().BeTrue();
        Text(result).Should().NotContain(OtherTitle);
    }

    [Fact]
    public void A_deny_list_alone_composes_the_reveal_instead_of_copying_the_screen()
    {
        using System.Diagnostics.Process current = System.Diagnostics.Process.GetCurrentProcess();
        Environment.SetEnvironmentVariable(ToolAccessPolicy.DeniedProcessNamesVariable, current.ProcessName);

        CallToolResult result = Observe(includeImage: true, includeOtherWindows: true);

        _painter.ScreenCopies.Should().Be(0);
        _painter.Printed.Should().NotContain(TargetHandle);
        JsonElement image = Data(result).GetProperty("image");
        image.GetProperty("source").GetString().Should().Be("composed");
        image.GetProperty("maskedWindows").GetInt32().Should().Be(1);
    }

    [Fact]
    public void With_a_process_list_a_permitted_window_is_drawn_although_it_is_not_the_target()
    {
        PermitOnlyThisProcess();
        _target.Clear();

        CallToolResult result = Observe(includeImage: true, includeOtherWindows: true);

        _painter.Printed.Should().Equal(TargetHandle);
        _painter.ScreenCopies.Should().Be(0);
        JsonElement image = Data(result).GetProperty("image");
        image.GetProperty("source").GetString().Should().Be("composed");
        image.GetProperty("maskedWindows").GetInt32().Should().Be(1);
    }

    [Fact]
    public void With_a_process_list_a_window_with_an_unreadable_name_stays_flat()
    {
        PermitOnlyThisProcess();
        _target.Clear();
        _reader.Windows[1] = _reader.Windows[1] with { ProcessName = string.Empty };

        CallToolResult result = Observe(includeImage: true, includeOtherWindows: true);

        _painter.Printed.Should().BeEmpty();
        _painter.ScreenCopies.Should().Be(0);
        Data(result).GetProperty("image").GetProperty("maskedWindows").GetInt32().Should().Be(2);
    }

    [Fact]
    public void Reveal_without_a_process_list_copies_the_screen_once()
    {
        CallToolResult result = Observe(includeImage: true, includeOtherWindows: true);

        _painter.ScreenCopies.Should().Be(1);
        _painter.Printed.Should().BeEmpty();
        Pixel(result, Overlap).Should().Be(FakeDesktopPainter.ScreenColor);
        JsonElement image = Data(result).GetProperty("image");
        image.GetProperty("source").GetString().Should().Be("screen");
        image.GetProperty("maskedWindows").GetInt32().Should().Be(0);
    }

    [Fact]
    public void A_screen_that_keeps_moving_is_retried_once_then_refused()
    {
        _reader.AfterRead = windows => windows[0] = windows[0] with
        {
            Bounds = windows[0].Bounds with { Left = windows[0].Bounds.Left + 1 },
        };

        CallToolResult result = Observe(includeImage: true, includeOtherWindows: true);

        _painter.ScreenCopies.Should().Be(2);
        result.IsError.Should().BeTrue();
        Text(result).Should().Contain("desktop_changed");
        result.Content.OfType<ImageContentBlock>().Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void A_window_that_cannot_be_seen_or_clicked_does_not_blank_the_picture(
        bool clickThrough, bool zeroAlpha, bool cloaked)
    {
        _reader.Windows.Insert(0, Window(0x30, AbsentProcess, "overlay", "Overlay", new(0, 0, 800, 600)) with
        {
            IsClickThrough = clickThrough,
            IsZeroAlpha = zeroAlpha,
            IsCloaked = cloaked,
        });

        CallToolResult result = Observe(includeImage: true);

        Pixel(result, TargetOnly).Should().Be(FakeDesktopPainter.WindowColor);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_hung_or_unprintable_target_window_is_flat(bool hung)
    {
        if (hung)
        {
            _reader.Windows[1] = _reader.Windows[1] with { IsHung = true };
        }
        else
        {
            _painter.Failing.Add(TargetHandle);
        }

        CallToolResult result = Observe(includeImage: true);

        Pixel(result, TargetOnly).Should().Be(FlatFill);
        Data(result).GetProperty("image").GetProperty("maskedWindows").GetInt32().Should().Be(2);
        _painter.Printed.Should().HaveCount(hung ? 0 : 1);
    }

    [Fact]
    public void The_inventory_names_monitors_and_windows_and_withholds_other_titles()
    {
        CallToolResult result = Observe();

        JsonElement data = Data(result);
        data.GetProperty("coordinateSpace").GetString().Should().Be("screen");
        JsonElement monitor = data.GetProperty("monitors")[0];
        monitor.GetProperty("index").GetInt32().Should().Be(1);
        monitor.GetProperty("primary").GetBoolean().Should().BeTrue();
        monitor.GetProperty("scale").GetDouble().Should().Be(1.5);
        monitor.GetProperty("workArea").GetProperty("height").GetInt32().Should().Be(560);
        JsonElement target = Listed(result, TargetHandle);
        target.GetProperty("title").GetString().Should().Be(TargetTitle);
        target.TryGetProperty("titleWithheld", out _).Should().BeFalse();
        target.GetProperty("state").GetString().Should().Be("normal");
        target.GetProperty("monitor").GetInt32().Should().Be(1);
        target.GetProperty("occluded").GetBoolean().Should().BeFalse();
        target.GetProperty("processName").GetString().Should().Be("app");
        target.GetProperty("className").GetString().Should().Be("class");
        Listed(result, OtherHandle).GetProperty("titleWithheld").GetBoolean().Should().BeTrue();
        Text(result).Should().NotContain(OtherTitle);
        data.GetProperty("session").GetProperty("locked").GetBoolean().Should().BeFalse();
        data.TryGetProperty("image", out _).Should().BeFalse();
        _painter.Printed.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, false, false, false)]
    [InlineData(null, false, true, false)]
    [InlineData(null, true, false, false)]
    [InlineData(null, true, true, false)]
    [InlineData("masked", false, false, false)]
    [InlineData("masked", false, true, false)]
    [InlineData("masked", true, false, true)]
    [InlineData(" MASKED ", true, true, true)]
    [InlineData("full", false, true, false)]
    [InlineData("full", true, false, true)]
    [InlineData("off", false, false, false)]
    [InlineData("Off", false, true, true)]
    [InlineData("off", true, false, true)]
    [InlineData(" off ", true, true, true)]
    public void The_host_lock_decides_what_a_call_may_reveal(
        string? setting, bool includeOtherWindows, bool includeImage, bool denied)
    {
        CallToolResult result = Observe(includeImage, includeOtherWindows, setting);

        if (denied)
        {
            result.IsError.Should().BeTrue();
            JsonElement root = Root(result);
            root.GetProperty("error").GetString().Should().StartWith("policy_denied:");
            root.GetProperty("data").GetProperty("code").GetString().Should().Be("policy_denied");
            root.GetProperty("data").GetProperty("retryable").GetBoolean().Should().BeFalse();
            _painter.ScreenCopies.Should().Be(0);
            _painter.Printed.Should().BeEmpty();
            return;
        }
        result.IsError.Should().BeFalse(Text(result));
        result.Content.OfType<ImageContentBlock>().Should().HaveCount(includeImage ? 1 : 0);
        bool titlesOff = setting?.Trim().Equals("off", StringComparison.OrdinalIgnoreCase) == true;
        Listed(result, TargetHandle).TryGetProperty("title", out _).Should().Be(!titlesOff);
        Listed(result, OtherHandle).TryGetProperty("title", out _).Should().Be(includeOtherWindows);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("masked", 0)]
    [InlineData("off", 0)]
    [InlineData("full", 1)]
    public void An_unknown_setting_is_reported(string? setting, int lines)
    {
        Observe(setting: setting);

        _warnings.Should().HaveCount(lines);
    }

    [Fact]
    public void The_tool_reads_the_host_variable()
    {
        string? saved = Environment.GetEnvironmentVariable(ObserveDesktopTool.CaptureVariable);
        Environment.SetEnvironmentVariable(ObserveDesktopTool.CaptureVariable, "off");
        try
        {
            CallToolResult result = ObserveDesktopTool.ObserveDesktop(Desktop(), _target, includeImage: true);

            Text(result).Should().Contain("policy_denied");
        }
        finally
        {
            Environment.SetEnvironmentVariable(ObserveDesktopTool.CaptureVariable, saved);
        }
    }

    [Fact]
    public void A_locked_session_gives_the_inventory_and_a_warning_but_no_image()
    {
        CallToolResult result = Observe(includeImage: true, locked: true);

        result.IsError.Should().BeFalse();
        result.Content.Should().ContainSingle();
        Data(result).GetProperty("session").GetProperty("locked").GetBoolean().Should().BeTrue();
        Data(result).GetProperty("warning").GetString().Should().Contain("locked");
        _painter.Printed.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void An_unknown_monitor_lists_the_valid_indexes(int monitor)
    {
        CallToolResult result = Observe(monitor: monitor);

        result.IsError.Should().BeTrue();
        Root(result).GetProperty("error").GetString().Should().Contain("Valid monitor indexes: 1.");
    }

    [Fact]
    public void A_scale_outside_the_range_is_refused()
    {
        CallToolResult result = Observe(includeImage: true, scale: 2);

        result.IsError.Should().BeTrue();
        Text(result).Should().Contain("scale must be between");
    }

    [Fact]
    public void The_capture_id_sends_a_target_pixel_to_the_target_and_refuses_a_flat_one()
    {
        CaptureStore captures = new(new ReaderProbe(_reader));

        CallToolResult result = Observe(includeImage: true, scale: 0.5, captures: captures);

        JsonElement image = Data(result).GetProperty("image");
        string id = image.GetProperty("captureId").GetString()!;
        image.GetProperty("hint").GetString().Should().Contain("captureId").And.Contain("processId");
        image.GetProperty("width").GetInt32().Should().Be(400);
        captures.TryResolvePoint(id, TargetProcess, 60, 60, null, out CapturedPoint point, out _).Should().BeTrue();
        point.Window.Handle.Should().Be(TargetHandle);
        point.X.Should().BeInRange(18, 22);
        captures.TryResolvePoint(id, TargetProcess, 125, 100, null, out _, out OperationResult? refusal)
            .Should().BeFalse();
        refusal!.Error.Should().StartWith("capture_point_unowned:");
    }

    private CallToolResult Observe(
        bool includeImage = false,
        bool includeOtherWindows = false,
        string? setting = null,
        bool locked = false,
        int? monitor = null,
        double? scale = null,
        CaptureStore? captures = null) =>
        ObserveDesktopTool.Observe(
            Desktop(), _target, new DesktopHost(setting, locked, _warnings.Add),
            monitor, includeImage, includeOtherWindows, scale, captures);

    private DesktopObserver Desktop() => new(_reader, _painter);

    private static void PermitOnlyThisProcess() =>
        Environment.SetEnvironmentVariable(
            ToolAccessPolicy.AllowedProcessIdsVariable,
            TargetProcess.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static WindowReading Window(
        long handle, int processId, string processName, string title, WindowBounds bounds) =>
        new(handle, processId, processName, title, "class", bounds);

    private static string Text(CallToolResult result) => result.Content.OfType<TextContentBlock>().Single().Text;

    private static JsonElement Root(CallToolResult result) => JsonDocument.Parse(Text(result)).RootElement;

    private static JsonElement Data(CallToolResult result) => Root(result).GetProperty("data");

    private static JsonElement Listed(CallToolResult result, long handle) =>
        Data(result).GetProperty("windows").EnumerateArray()
            .Single(window => window.GetProperty("windowHandle").GetInt64() == handle);

    private static Color Pixel(CallToolResult result, Point point)
    {
        using MemoryStream png = new(
            result.Content.OfType<ImageContentBlock>().Single().DecodedData.ToArray());
        using Bitmap image = new(png);
        return image.GetPixel(point.X, point.Y);
    }

    private sealed class ReaderProbe(FakeDesktopReader reader) : ICaptureWindowProbe
    {
        public CaptureWindowState? Read(long handle) =>
            reader.Windows.FirstOrDefault(window => window.Handle == handle) is { } window
                ? new CaptureWindowState(window.ProcessId, null, window.Bounds, window.Title)
                : null;
    }
}
