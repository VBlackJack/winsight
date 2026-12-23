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

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class AppLauncherCloseTests
{
    private const int Pid = 4100;
    private const int AccessDenied = 5;
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    /// <summary>A process that exits once the fake clock reaches <see cref="ExitsAtMs"/>.</summary>
    private sealed class FakeProcess : ICloseableProcess, ILaunchEnvironment
    {
        private long _elapsedMs;

        public long ExitsAtMs { get; set; } = long.MaxValue;
        public bool Gone { get; set; }
        public bool HasMainWindow { get; init; } = true;
        public Exception? CloseFault { get; init; }
        public Exception? KillFault { get; init; }
        public Exception? WaitFault { get; init; }
        public Exception? ExitQueryFault { get; init; }
        public bool GoneAfterFault { get; init; }
        public IReadOnlyList<WindowDescriptor> Windows { get; init; } = [];
        public List<int> Waits { get; } = [];
        public int CloseRequests { get; private set; }
        public int Kills { get; private set; }

        public bool HasExited => ExitQueryFault is null ? _elapsedMs >= ExitsAtMs : throw Fail(ExitQueryFault);

        public bool CloseMainWindow()
        {
            CloseRequests++;
            return CloseFault is null ? HasMainWindow : throw Fail(CloseFault);
        }

        public bool WaitForExit(int milliseconds)
        {
            if (WaitFault is not null)
            {
                throw Fail(WaitFault);
            }
            Waits.Add(milliseconds);
            _elapsedMs += milliseconds;
            return _elapsedMs >= ExitsAtMs;
        }

        public void KillTree()
        {
            Kills++;
            if (KillFault is not null)
            {
                throw Fail(KillFault);
            }
            ExitsAtMs = _elapsedMs;
        }

        private Exception Fail(Exception fault)
        {
            Gone |= GoneAfterFault;
            return fault;
        }

        public void Dispose()
        {
        }

        public ICloseableProcess? FindProcess(int processId) => Gone ? null : this;

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId)
        {
            processId.Should().Be(Pid, "only the closed process may have its titles read");
            return Windows;
        }

        public bool FileExists(string path) => true;
        public ILaunchedProcess Start(ProcessStartInfo startInfo) => throw new NotSupportedException();
        public string? AliasPackageFamily(string path) => null;
        public string? ProcessPackageFamily(int processId) => null;
        public int ActivateApplication(string appId, string? arguments) => throw new NotSupportedException();

        public IReadOnlyList<int> HostedByWindow(long windowHandle) => [];

        public int? WindowOwner(long windowHandle) => null;

        public bool WindowExists(long windowHandle) => false;

        public int PostClose(long windowHandle) => 0;

        public long ElapsedMs() => _elapsedMs;
        public void Sleep(int milliseconds) => _elapsedMs += milliseconds;
    }

    private static OperationResult Close(FakeProcess process, bool force = false, int? timeoutMs = null) =>
        timeoutMs is int timeout
            ? new AppLauncher(process).Close(Pid, force, timeout)
            : new AppLauncher(process).Close(Pid, force);

    private static JsonElement Data(OperationResult result) =>
        JsonSerializer.SerializeToElement(result.Data, WebJson);

    private static WindowDescriptor Window(long handle, string title, string kind, bool isModal) =>
        new(Pid, handle, title, "editor", false, 0, 0, 400, 300, kind, "Window", IsModal: isModal);

    [Fact]
    public void Process_that_is_already_gone_is_a_success()
    {
        OperationResult result = Close(new FakeProcess { Gone = true });

        result.Success.Should().BeTrue();
        Data(result).GetProperty("alreadyExited").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void Graceful_close_succeeds_when_the_process_exits_in_time()
    {
        FakeProcess process = new() { ExitsAtMs = 700 };

        OperationResult result = Close(process);

        result.Success.Should().BeTrue();
        process.Kills.Should().Be(0);
    }

    [Theory]
    [InlineData(null, 5_000)]
    [InlineData(1, 1)]
    [InlineData(1_250, 1_250)]
    [InlineData(30_000, 30_000)]
    public void Grace_period_is_waited_in_short_slices(int? timeoutMs, int expectedTotalMs)
    {
        FakeProcess process = new();

        OperationResult result = Close(process, timeoutMs: timeoutMs);

        result.Success.Should().BeFalse();
        process.Waits.Sum().Should().Be(expectedTotalMs);
        process.Waits.Should().OnlyContain(slice => slice <= 250);
        process.Kills.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30_001)]
    public void Grace_period_out_of_bounds_is_refused_before_anything_is_closed(int timeoutMs)
    {
        FakeProcess process = new();

        OperationResult result = Close(process, timeoutMs: timeoutMs);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("timeoutMs");
        process.CloseRequests.Should().Be(0);
    }

    [Fact]
    public void Still_running_lists_the_windows_of_the_process_modal_first()
    {
        FakeProcess process = new()
        {
            Windows =
            [
                Window(0x1, "Editor", WindowClassifier.KindMain, isModal: false),
                Window(0x2, "Save changes?", WindowClassifier.KindDialog, isModal: true),
            ],
        };

        OperationResult result = Close(process, timeoutMs: 100);

        result.Success.Should().BeFalse();
        JsonElement data = Data(result);
        data.GetProperty("code").GetString().Should().Be("still_running");
        data.GetProperty("processId").GetInt32().Should().Be(Pid);
        data.GetProperty("stillRunning").GetBoolean().Should().BeTrue();
        data.GetProperty("closeRequested").GetBoolean().Should().BeTrue();
        data.GetProperty("forced").GetBoolean().Should().BeFalse();
        JsonElement[] windows = data.GetProperty("blockingWindows").EnumerateArray().ToArray();
        windows.Select(w => w.GetProperty("windowHandle").GetInt64()).Should().Equal(0x2, 0x1);
        windows[0].GetProperty("title").GetString().Should().Be("Save changes?");
        windows[0].GetProperty("kind").GetString().Should().Be(WindowClassifier.KindDialog);
        windows[0].GetProperty("isModal").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void Process_without_a_window_to_close_is_reported_without_waiting()
    {
        FakeProcess process = new() { HasMainWindow = false };

        OperationResult result = Close(process);

        Data(result).GetProperty("code").GetString().Should().Be("still_running");
        Data(result).GetProperty("closeRequested").GetBoolean().Should().BeFalse();
        process.Waits.Should().BeEmpty();
    }

    [Fact]
    public void Force_kills_the_tree_without_asking_the_window()
    {
        FakeProcess process = new();

        OperationResult result = Close(process, force: true);

        result.Success.Should().BeTrue();
        Data(result).GetProperty("forced").GetBoolean().Should().BeTrue();
        process.Kills.Should().Be(1);
        process.CloseRequests.Should().Be(0);
    }

    [Theory]
    [InlineData("close")]
    [InlineData("wait")]
    [InlineData("exitQuery")]
    [InlineData("kill")]
    [InlineData("killTree")]
    public void Access_denied_has_its_own_code(string step)
    {
        Win32Exception denied = new(AccessDenied);
        FakeProcess process = new()
        {
            CloseFault = step == "close" ? denied : null,
            WaitFault = step == "wait" ? denied : null,
            ExitQueryFault = step == "exitQuery" ? denied : null,
            HasMainWindow = step != "exitQuery",
            KillFault = step switch
            {
                "kill" => denied,
                "killTree" => new AggregateException(denied),
                _ => null,
            },
        };

        OperationResult result = Close(process, force: step.StartsWith("kill", StringComparison.Ordinal));

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be("access_denied");
        Data(result).GetProperty("processId").GetInt32().Should().Be(Pid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Process_that_vanishes_under_the_call_is_a_success(bool force)
    {
        InvalidOperationException vanished = new("No process is associated with this object.");
        FakeProcess process = new()
        {
            CloseFault = vanished,
            KillFault = vanished,
            ExitQueryFault = vanished,
            GoneAfterFault = true,
        };

        OperationResult result = Close(process, force);

        result.Success.Should().BeTrue();
        Data(result).GetProperty("alreadyExited").GetBoolean().Should().BeTrue();
    }
}
