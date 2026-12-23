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
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Winsight.Core.Modules.VisualRegression;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// The whole compare_visual_baseline call while the person has stopped Winsight, on a real window that this test
/// creates off screen and never activates.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class StopSwitchBaselineToolTests : IDisposable
{
    private const string BaselineKey = "stopped.png";
    private const int PictureRetryMs = 100;
    private static readonly TimeSpan PictureBound = TimeSpan.FromSeconds(10);

    private readonly GuardrailScope _scope = new();
    private readonly OffScreenWindow _window;

    public StopSwitchBaselineToolTests()
    {
        _scope.Set(CompareVisualBaselineTool.BaselineDirectoryVariable, _scope.Directory)
            .Set(ScreenshotOutput.OutputDirectoryVariable, _scope.Directory)
            .Set(ToolAccessPolicy.DryRunVariable, null);
        _window = new OffScreenWindow();
    }

    public void Dispose()
    {
        _window.Dispose();
        _scope.Dispose();
    }

    [Fact]
    public void While_stopped_the_update_of_an_existing_baseline_is_an_error_and_its_bytes_stay()
    {
        byte[] saved = CreateBaseline();
        _scope.Stop.Set();

        CallToolResult result = Compare(updateBaseline: true);

        result.IsError.Should().BeTrue();
        GuardrailScope.Code(Json(result)).Should().Be(UserActivityPolicy.StoppedByUserCode);
        File.ReadAllBytes(BaselinePath).Should().Equal(saved);
    }

    [Fact]
    public void While_stopped_a_comparison_against_an_existing_baseline_gives_its_verdict()
    {
        CreateBaseline();
        _scope.Stop.Set();

        CallToolResult result = Compare(updateBaseline: false);

        JsonElement json = Json(result);
        json.GetProperty("data").GetProperty("verdict").GetString()
            .Should().Be(VisualDiffVerdicts.Pass, json.ToString());
    }

    private string BaselinePath => Path.Combine(_scope.Directory, BaselineKey);

    // A byte after the end of the image keeps it readable and tells the saved file from a new capture of the window.
    private byte[] CreateBaseline()
    {
        SavePictureOfTheWindow();
        using (FileStream file = new(BaselinePath, FileMode.Append))
        {
            file.WriteByte(0);
        }
        return File.ReadAllBytes(BaselinePath);
    }

    // The first pictures of a window nothing has pictured yet can come back empty, a single colour.
    private void SavePictureOfTheWindow()
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (true)
        {
            CallToolResult saved = Compare(updateBaseline: true);
            saved.IsError.Should().NotBe(true, Json(saved).ToString());
            if (!IsSingleColour(BaselinePath))
            {
                return;
            }
            elapsed.Elapsed.Should().BeLessThan(
                PictureBound, "the capture of the test window should show its title, not a single colour");
            Thread.Sleep(PictureRetryMs);
        }
    }

    private static bool IsSingleColour(string path)
    {
        using Bitmap image = new(path);
        int first = image.GetPixel(0, 0).ToArgb();
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (image.GetPixel(x, y).ToArgb() != first)
                {
                    return false;
                }
            }
        }
        return true;
    }

    // The window is named to the capture: a system overlay can be the main window of the test process.
    private CallToolResult Compare(bool updateBaseline) => CompareVisualBaselineTool.CompareVisualBaseline(
        new WindowCapture(
            NativeWindowFocusBackend.Instance.IsResponding, WindowCapture.TryPrintWindow,
            _ => OffScreenWindow.Bounds, (_, _) => _window.Handle), new VisualDiffer(), new SessionTarget(), BaselineKey,
        updateBaseline: updateBaseline, includeImage: false, processId: Environment.ProcessId);

    private static JsonElement Json(CallToolResult result) =>
        GuardrailScope.Parse(result.Content.OfType<TextContentBlock>().First().Text);

    /// <summary>A visible window outside every monitor, with its own message loop.</summary>
    private sealed class OffScreenWindow : IDisposable
    {
        private const string SystemClass = "STATIC";
        private const string Title = "Winsight test baseline window";
        private const uint PopupStyle = 0x80000000;
        private const uint ToolWindowStyle = 0x00000080;
        private const uint NoActivateStyle = 0x08000000;
        private const int ShowWithoutActivating = 4;
        private const uint QuitMessage = 0x0012;
        private const int OffScreenCoordinate = -20000;
        private const int Width = 240;
        private const int Height = 120;
        private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

        public static readonly WindowBounds Bounds = new(OffScreenCoordinate, OffScreenCoordinate, Width, Height);

        private readonly ManualResetEventSlim _ready = new();
        private readonly Thread _thread;
        private uint _threadId;
        private IntPtr _handle;

        public OffScreenWindow()
        {
            _thread = new Thread(Pump) { IsBackground = true };
            _thread.Start();
            _ready.Wait(Bound).Should().BeTrue("the window thread should start");
            _handle.Should().NotBe(IntPtr.Zero);
        }

        public IntPtr Handle => _handle;

        public void Dispose()
        {
            PostThreadMessage(_threadId, QuitMessage, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(Bound);
            _ready.Dispose();
        }

        private void Pump()
        {
            _threadId = GetCurrentThreadId();
            _handle = CreateWindowEx(
                ToolWindowStyle | NoActivateStyle, SystemClass, Title, PopupStyle,
                OffScreenCoordinate, OffScreenCoordinate, Width, Height,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (_handle != IntPtr.Zero)
            {
                ShowWindow(_handle, ShowWithoutActivating);
                // Painted before the first capture, which would otherwise picture an empty window.
                UpdateWindow(_handle);
            }
            _ready.Set();
            while (GetMessage(out Message message, IntPtr.Zero, 0, 0) > 0)
            {
                DispatchMessage(ref message);
            }
            if (_handle != IntPtr.Zero)
            {
                DestroyWindow(_handle);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Message
        {
            public IntPtr Window;
            public uint Id;
            public IntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            uint extendedStyle, string className, string title, uint style, int x, int y, int width, int height,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool UpdateWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr window);

        [DllImport("user32.dll", EntryPoint = "GetMessageW")]
        private static extern int GetMessage(out Message message, IntPtr window, uint first, uint last);

        [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
        private static extern IntPtr DispatchMessage(ref Message message);

        [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")]
        private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
    }
}
