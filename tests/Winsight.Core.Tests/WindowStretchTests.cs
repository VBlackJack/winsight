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

using FluentAssertions;
using Winsight.Core.Modules.Desktop;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>Which windows Windows stretches, so their print cannot be placed.</summary>
public sealed class WindowStretchTests
{
    private const int Unaware = 0;
    private const int SystemAware = 1;
    private const int PerMonitorAware = 2;
    private const int Unreadable = -1;

    [Theory]
    [InlineData(Unaware, 96, 144, true)]
    [InlineData(SystemAware, 96, 144, true)]
    [InlineData(SystemAware, 144, 96, true)]
    [InlineData(SystemAware, 144, 144, false)]
    [InlineData(Unaware, 96, 96, false)]
    [InlineData(PerMonitorAware, 96, 144, false)]
    [InlineData(Unreadable, 96, 144, false)]
    [InlineData(Unaware, 0, 144, false)]
    [InlineData(Unaware, 96, 0, false)]
    public void Only_a_window_that_does_not_follow_the_scale_of_its_monitor_is_stretched(
        int awareness, int windowDpi, int monitorDpi, bool expected)
    {
        WindowStretch.IsStretched(awareness, (uint)windowDpi, (uint)monitorDpi).Should().Be(expected);
    }
}
