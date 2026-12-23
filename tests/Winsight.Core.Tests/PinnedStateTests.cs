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

using System.Runtime.InteropServices;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

#pragma warning disable CA2201 // Simulates runtime-originated COM failures.

namespace Winsight.Core.Tests;

/// <summary>A pinned read never passes on a default.</summary>
public sealed class PinnedStateTests
{
    [Fact]
    public void Visibility_and_focus_come_from_the_raw_reads()
    {
        ElementState? state = UiaSceneDriver.ReadLive(State, static () => true, static () => true);

        state!.IsVisible.Should().BeFalse();
        state.HasKeyboardFocus.Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_failed_raw_read_gives_no_state(bool offscreenFails)
    {
        static bool Fail() => throw new COMException("gone", unchecked((int)0x80040201));

        ElementState? state = UiaSceneDriver.ReadLive(
            State, offscreenFails ? Fail : static () => false, offscreenFails ? static () => false : Fail);

        state.Should().BeNull();
    }

    private static ElementState State() =>
        new("", "Save", "Button", "Button", "App", true, true, false, null, null, null, null, 0, 0, 10, 10);
}
