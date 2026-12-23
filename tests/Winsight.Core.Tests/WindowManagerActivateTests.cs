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

using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class WindowManagerActivateTests
{
    private const int Pid = 4242;
    private const long Handle = 77;

    private sealed class Surface : IWindowSurface
    {
        public int? Owner { get; set; } = Pid;
        public string? FocusError { get; init; }
        public bool OwnerChangesUnderLease { get; init; }
        public List<long> Focused { get; } = [];
        public bool Leased { get; private set; }

        public int? OwnerOf(long windowHandle) => Owner;

        public List<(IntPtr Handle, string Title)> VisibleWindows(int processId) => [(new IntPtr(Handle), "Second")];

        public IDisposable AcquireInputLease()
        {
            Leased = true;
            if (OwnerChangesUnderLease)
            {
                Owner = 1;
            }
            return Stream.Null;
        }

        public WindowFocusResult Focus(IntPtr window, string title, int processId)
        {
            Focused.Add(window);
            return FocusError is null
                ? WindowFocusResult.Ok(window, title)
                : WindowFocusResult.Failure(FocusError, window, title);
        }

        public (string State, WindowBounds Bounds)? Read(IntPtr window) =>
            (WindowManager.StateNormal, new WindowBounds(1, 2, 300, 200));
    }

    private static string? Code(OperationResult result) =>
        JsonSerializer.SerializeToElement(result.Data).GetProperty("code").GetString();

    [Fact]
    public void Activate_takes_the_lease_focuses_the_named_window_and_reports_the_foreground()
    {
        Surface surface = new();

        OperationResult result = new WindowManager(surface).Apply(Pid, WindowAction.Activate, windowHandle: Handle);

        result.Data.Should().Be(new WindowStateResult(
            Handle, "Second", "Activate", WindowManager.StateNormal, 1, 2, 300, 200, true, Foreground: true));
        surface.Leased.Should().BeTrue();
        surface.Focused.Should().Equal(new IntPtr(Handle));
    }

    [Fact]
    public void A_focus_failure_is_returned()
    {
        OperationResult result = new WindowManager(new Surface { FocusError = "Focus did not move." })
            .Apply(Pid, WindowAction.Activate, windowHandle: Handle);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Focus did not move.");
    }

    [Theory]
    [InlineData(1, "window_not_in_process")]
    [InlineData(null, "window_not_found")]
    public void A_handle_outside_the_process_is_not_acted_on(int? owner, string code)
    {
        Surface surface = new() { Owner = owner };

        OperationResult result = new WindowManager(surface).Apply(Pid, WindowAction.Activate, windowHandle: Handle);

        Code(result).Should().Be(code);
        surface.Leased.Should().BeFalse();
        surface.Focused.Should().BeEmpty();
    }

    [Fact]
    public void The_owner_is_read_again_just_before_acting()
    {
        Surface surface = new() { OwnerChangesUnderLease = true };

        OperationResult result = new WindowManager(surface).Apply(Pid, WindowAction.Activate, windowHandle: Handle);

        Code(result).Should().Be("window_not_in_process");
        surface.Focused.Should().BeEmpty();
    }

    [Fact]
    public void A_handle_and_a_title_together_are_invalid() =>
        Code(new WindowManager(new Surface()).Apply(
                Pid, WindowAction.Activate, windowTitle: "Second", windowHandle: Handle))
            .Should().Be("invalid_arguments");

    [Fact]
    public void Activate_is_parsed_and_listed()
    {
        WindowActionParser.TryParse("activate", out WindowAction action).Should().BeTrue();
        action.Should().Be(WindowAction.Activate);
        WindowActionParser.AcceptedValues.Should().Contain("activate");
    }
}
