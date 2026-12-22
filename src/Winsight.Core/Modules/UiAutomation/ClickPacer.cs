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
using FlaUI.Core.Input;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Remembers the last press of each button, so that two separate clicks at one
/// place are never read by Windows as a double click. The caller does the
/// waiting, outside any input bracket.
/// </summary>
internal sealed class ClickPacer
{
    /// <summary>Added to the double-click time: message times move in steps of the system timer.</summary>
    private const int TimerMarginMs = 32;

    private readonly Func<long> _nowMs;
    private readonly Func<int> _doubleClickMs;
    private readonly Func<Size> _doubleClickArea;
    private readonly Dictionary<MouseButton, (Point Point, long AtMs)> _last = new();

    public ClickPacer(Func<long> nowMs, Func<int> doubleClickMs, Func<Size> doubleClickArea)
    {
        _nowMs = nowMs;
        _doubleClickMs = doubleClickMs;
        _doubleClickArea = doubleClickArea;
    }

    /// <summary>Milliseconds to wait before pressing <paramref name="button"/> at <paramref name="point"/>.</summary>
    public int DelayFor(MouseButton button, Point point)
    {
        if (!_last.TryGetValue(button, out (Point Point, long AtMs) last))
        {
            return 0;
        }
        Size area = _doubleClickArea();
        if (Math.Abs((long)point.X - last.Point.X) > area.Width || Math.Abs((long)point.Y - last.Point.Y) > area.Height)
        {
            return 0;
        }
        long remaining = _doubleClickMs() + TimerMarginMs - (_nowMs() - last.AtMs);
        return (int)Math.Max(0, remaining);
    }

    /// <summary>Note a press that was just sent.</summary>
    public void Record(MouseButton button, Point point) => _last[button] = (point, _nowMs());
}
