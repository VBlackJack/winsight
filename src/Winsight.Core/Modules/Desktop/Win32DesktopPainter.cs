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
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Modules.Desktop;

/// <summary>PrintWindow and screen copy, shared with window captures.</summary>
[SupportedOSPlatform("windows")]
internal sealed class Win32DesktopPainter : IDesktopPainter
{
    internal const int ResponseTimeoutMs = 250;

    private readonly Func<IntPtr, int, bool> _isResponding;
    private readonly Func<Graphics, IntPtr, bool> _print;

    public Win32DesktopPainter()
        : this(
            NativeWindowFocusBackend.Instance.IsResponding,
            (graphics, hwnd) => WindowCapture.TryPrintWindow(graphics, hwnd, out _))
    {
    }

    internal Win32DesktopPainter(Func<IntPtr, int, bool> isResponding, Func<Graphics, IntPtr, bool> print)
    {
        _isResponding = isResponding;
        _print = print;
    }

    public bool TryPrintWindow(long handle, Bitmap destination)
    {
        IntPtr hwnd = new(handle);
        // PrintWindow waits on the window's own thread. A freeze that starts between
        // this probe and the print is still possible.
        if (!_isResponding(hwnd, ResponseTimeoutMs))
        {
            return false;
        }
        using Graphics graphics = Graphics.FromImage(destination);
        return _print(graphics, hwnd);
    }

    public void CopyScreen(WindowBounds area, Bitmap destination)
    {
        using Graphics graphics = Graphics.FromImage(destination);
        WindowCapture.CaptureScreenRect(
            graphics, new ScreenBlitRect(area.Left, area.Top, 0, 0, area.Width, area.Height));
    }
}
