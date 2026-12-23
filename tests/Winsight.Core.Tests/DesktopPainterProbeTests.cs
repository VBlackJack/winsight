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
using FluentAssertions;
using Winsight.Core.Modules.Desktop;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>PrintWindow is only asked of a window that has just answered.</summary>
[SupportedOSPlatform("windows")]
public sealed class DesktopPainterProbeTests
{
    private const long Handle = 0x42;
    private const int ExpectedTimeoutMs = 250;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_a_window_that_answers_the_probe_is_printed(bool responding)
    {
        List<(IntPtr Window, int TimeoutMs)> probes = new();
        List<IntPtr> printed = new();
        Win32DesktopPainter painter = new(
            (window, timeoutMs) =>
            {
                probes.Add((window, timeoutMs));
                return responding;
            },
            (_, window) =>
            {
                printed.Add(window);
                return true;
            });
        using Bitmap destination = new(4, 4);

        bool painted = painter.TryPrintWindow(Handle, destination);

        painted.Should().Be(responding);
        probes.Should().Equal((new IntPtr(Handle), ExpectedTimeoutMs));
        printed.Should().HaveCount(responding ? 1 : 0);
    }
}
