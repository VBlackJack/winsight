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
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class WindowHandleToolTests
{
    private const int Pid = 999_999_850;
    private const int OtherPid = 999_999_840;
    private const long Handle = 11;
    private const long ForeignHandle = 22;

    private sealed class Desktop : ILaunchEnvironment, ICloseableProcess, IWindowSurface
    {
        // Waits advance the clock, or a process that stays would be waited for forever.
        private long _elapsedMs;

        public bool Exits { get; init; }
        public bool Open { get; private set; } = true;
        public int Kills { get; private set; }

        public int? WindowOwner(long windowHandle) => windowHandle switch
        {
            Handle when Open => Pid,
            ForeignHandle => OtherPid,
            _ => null,
        };

        public int? OwnerOf(long windowHandle) => WindowOwner(windowHandle);

        public bool WindowExists(long windowHandle) => Open;

        public int PostClose(long windowHandle)
        {
            Open = false;
            return 0;
        }

        public ICloseableProcess? FindProcess(int processId) => this;

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) => [];

        public bool HasExited => Exits;

        public bool CloseMainWindow() => true;

        public bool WaitForExit(int milliseconds)
        {
            Sleep(milliseconds);
            return Exits;
        }

        public void KillTree() => Kills++;

        public List<(IntPtr Handle, string Title)> VisibleWindows(int processId) => [(new IntPtr(Handle), "One")];

        public IDisposable AcquireInputLease() => Stream.Null;

        public WindowFocusResult Focus(IntPtr window, string title, int processId) => WindowFocusResult.Ok(window, title);

        public (string State, WindowBounds Bounds)? Read(IntPtr window) =>
            (WindowManager.StateNormal, new WindowBounds(0, 0, 10, 10));

        public bool FileExists(string path) => true;

        public ILaunchedProcess Start(ProcessStartInfo startInfo) => throw new NotSupportedException();

        public int ActivateApplication(string appId, string? arguments) => throw new NotSupportedException();

        public string? AliasPackageFamily(string path) => null;

        public string? ProcessPackageFamily(int processId) => null;

        public IReadOnlyList<int> HostedByWindow(long windowHandle) => [];

        public long ElapsedMs() => _elapsedMs;

        public void Sleep(int milliseconds) => _elapsedMs += milliseconds;

        public void Dispose()
        {
        }
    }

    private static GuardrailScope Scope()
    {
        GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DryRunVariable, null)
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessIdsVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, null)
            .Set(ToolAccessPolicy.DeniedProcessNamesVariable, null);
        ToolAccessPolicy.IsOwnHost = _ => false;
        return scope;
    }

    private static JsonElement Close(
        Desktop desktop, SessionTarget target, long? windowHandle, bool force = false, int? processId = null) =>
        GuardrailScope.Parse(LifecycleTool.CloseApp(
            new AppLauncher(desktop), target, force, processId, windowHandle: windowHandle));

    private static SessionTarget Targeting(int processId)
    {
        SessionTarget target = new();
        target.Set(processId, "editor");
        return target;
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Closing_a_window_forgets_the_target_only_when_the_process_ended(bool exits, bool kept)
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope();
        SessionTarget target = Targeting(Pid);

        JsonElement data = Close(new Desktop { Exits = exits }, target, Handle).GetProperty("data");

        data.GetProperty("closed").GetBoolean().Should().BeTrue();
        data.GetProperty("processExited").GetBoolean().Should().Be(exits);
        (target.ProcessId == Pid).Should().Be(kept);
        target.Aliases.ContainsKey("editor").Should().Be(kept);
    }

    [Fact]
    public void A_handle_alone_gives_the_process()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope();

        JsonElement data = Close(new Desktop(), new SessionTarget(), Handle).GetProperty("data");

        data.GetProperty("processId").GetInt32().Should().Be(Pid);
    }

    [Fact]
    public void A_handle_alone_of_a_host_application_is_refused()
    {
        using GuardrailScope scope = Scope();
        ToolAccessPolicy.IsOwnHost = id => id == Pid;
        Desktop desktop = new();

        JsonElement result = Close(desktop, new SessionTarget(), Handle);

        GuardrailScope.Code(result).Should().Be("own_host_protected");
        desktop.Open.Should().BeTrue();
    }

    [Theory]
    [InlineData(ForeignHandle, "window_not_in_process")]
    [InlineData(99L, "window_not_found")]
    public void Both_tools_refuse_a_handle_outside_the_target(long handle, string code)
    {
        using GuardrailScope scope = Scope();
        Desktop desktop = new();

        JsonElement closed = Close(desktop, Targeting(Pid), handle);
        JsonElement activated = GuardrailScope.Parse(ManageWindowTool.ManageWindow(
            new WindowManager(desktop), Targeting(Pid), "activate", windowHandle: handle));

        GuardrailScope.Code(closed).Should().Be(code);
        GuardrailScope.Code(activated).Should().Be(code);
        desktop.Open.Should().BeTrue();
    }

    [Fact]
    public void Activate_answers_the_window_state_and_the_foreground()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = Scope();

        JsonElement data = GuardrailScope.Parse(ManageWindowTool.ManageWindow(
            new WindowManager(new Desktop()), new SessionTarget(), "activate", windowHandle: Handle))
            .GetProperty("data");

        data.GetProperty("foreground").GetBoolean().Should().BeTrue();
        data.GetProperty("windowHandle").GetInt64().Should().Be(Handle);
    }

    [Fact]
    public void A_handle_with_a_title_is_invalid()
    {
        using GuardrailScope scope = Scope();

        JsonElement result = GuardrailScope.Parse(ManageWindowTool.ManageWindow(
            new WindowManager(new Desktop()), Targeting(Pid), "activate", windowTitle: "One", windowHandle: Handle));

        GuardrailScope.Code(result).Should().Be("invalid_arguments");
    }

    [Fact]
    public void Force_cannot_take_a_window_handle()
    {
        using GuardrailScope scope = Scope();
        Desktop desktop = new();

        JsonElement result = Close(desktop, Targeting(Pid), Handle, force: true);

        GuardrailScope.Code(result).Should().Be("invalid_arguments");
        desktop.Kills.Should().Be(0);
        desktop.Open.Should().BeTrue();
    }

    [Theory]
    [InlineData("ApplicationFrameHost")]
    [InlineData("explorer")]
    public void A_shared_host_process_is_not_killed(string name)
    {
        using GuardrailScope scope = Scope();
        ToolAccessPolicy.ReadProcessName = _ => new ProcessNameReading(true, name);
        Desktop desktop = new();

        JsonElement result = Close(desktop, new SessionTarget(), windowHandle: null, force: true, processId: Pid);

        GuardrailScope.Code(result).Should().Be("shared_host_process");
        result.GetProperty("error").GetString().Should().Contain("windowHandle");
        desktop.Kills.Should().Be(0);
    }
}
