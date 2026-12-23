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
using Winsight.Core.Modules.Desktop;

namespace Winsight.Mcp.Tests;

internal sealed class FakeDesktopReader : IDesktopReader
{
    public List<MonitorReading> Monitors { get; } =
    [
        new(true, new WindowBounds(0, 0, 800, 600), new WindowBounds(0, 0, 800, 560), 144),
    ];

    /// <summary>Topmost first.</summary>
    public List<WindowReading> Windows { get; } = new();

    /// <summary>Runs after each window read, so a test can move the desktop.</summary>
    public Action<List<WindowReading>>? AfterRead { get; set; }

    public IReadOnlyList<MonitorReading> ReadMonitors() => Monitors;

    public IReadOnlyList<WindowReading> ReadWindows()
    {
        List<WindowReading> read = Windows.ToList();
        AfterRead?.Invoke(Windows);
        return read;
    }
}

[SupportedOSPlatform("windows")]
internal sealed class FakeDesktopPainter : IDesktopPainter
{
    public static readonly Color WindowColor = Color.FromArgb(0, 128, 0);
    public static readonly Color ScreenColor = Color.FromArgb(0, 0, 200);

    public List<long> Printed { get; } = new();

    public HashSet<long> Failing { get; } = new();

    public int ScreenCopies { get; private set; }

    public bool TryPrintWindow(long handle, Bitmap destination)
    {
        Printed.Add(handle);
        if (Failing.Contains(handle))
        {
            return false;
        }
        Fill(destination, WindowColor);
        return true;
    }

    public void CopyScreen(WindowBounds area, Bitmap destination)
    {
        ScreenCopies++;
        Fill(destination, ScreenColor);
    }

    private static void Fill(Bitmap bitmap, Color color)
    {
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.Clear(color);
    }
}
