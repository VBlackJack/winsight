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
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class AppLauncherHandoffTests
{
    private sealed class FakeLaunchedProcess(int id, int exitCode, int exitAfterRefreshCount) : ILaunchedProcess
    {
        private int _refreshes;

        public int Id => id;
        public bool HasExited { get; private set; }
        public int ExitCode => exitCode;

        public void Refresh()
        {
            _refreshes++;
            if (exitAfterRefreshCount >= 0 && _refreshes >= exitAfterRefreshCount)
            {
                HasExited = true;
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeLaunchEnvironment : ILaunchEnvironment
    {
        private readonly Func<ProcessStartInfo, ILaunchedProcess> _starter;
        private readonly Func<long, IReadOnlyList<WindowDescriptor>> _windowsAtTime;
        private long _elapsedMs;

        public FakeLaunchEnvironment(
            Func<ProcessStartInfo, ILaunchedProcess> starter,
            Func<long, IReadOnlyList<WindowDescriptor>> windowsAtTime)
        {
            _starter = starter;
            _windowsAtTime = windowsAtTime;
        }

        public string? AliasFamily { get; init; }

        public Dictionary<int, string> ProcessFamilies { get; } = [];

        public bool ExecutableExists { get; init; } = true;

        public bool FileExists(string path) => ExecutableExists;

        public ICloseableProcess? FindProcess(int processId) => null;

        public string? AliasPackageFamily(string path) => AliasFamily;

        public string? ProcessPackageFamily(int processId) => ProcessFamilies.GetValueOrDefault(processId);

        public ILaunchedProcess Start(ProcessStartInfo startInfo) => _starter(startInfo);

        public IReadOnlyList<WindowDescriptor> ListWindows(int? processId)
        {
            IReadOnlyList<WindowDescriptor> all = _windowsAtTime(_elapsedMs);
            return processId is int pid
                ? all.Where(w => w.ProcessId == pid).ToList()
                : all;
        }

        public int ActivateApplication(string appId, string? arguments) => throw new NotSupportedException();

        public IReadOnlyList<int> HostedByWindow(long windowHandle) => [];

        public int? WindowOwner(long windowHandle) => null;

        public bool WindowExists(long windowHandle) => false;

        public int PostClose(long windowHandle) => 0;

        public long ElapsedMs() => _elapsedMs;

        public void Sleep(int milliseconds) => _elapsedMs += milliseconds;
    }

    private static WindowDescriptor Window(int pid, long handle, string title, string processName) =>
        new(pid, handle, title, processName, true, 0, 0, 800, 600, WindowClassifier.KindMain, "WindowClass");

    [Fact]
    public void Stub_launcher_exiting_with_code_0_binds_to_handed_off_window_and_reports_handedOffToProcessId()
    {
        WindowDescriptor existing = Window(100, 0x10, "Terminal", "WindowsTerminal");
        WindowDescriptor packagedNotepad = Window(4242, 0x20, "Untitled - Notepad", "Notepad");

        FakeLaunchEnvironment env = new(
            _ => new FakeLaunchedProcess(id: 3001, exitCode: 0, exitAfterRefreshCount: 1),
            elapsed => elapsed >= 300 ? [existing, packagedNotepad] : [existing]);
        AppLauncher launcher = new(env);

        OperationResult result = launcher.Launch(@"C:\Windows\System32\notepad.exe", timeoutMs: 2_000);

        result.Success.Should().BeTrue();
        LaunchResult launched = result.Data.Should().BeOfType<LaunchResult>().Subject;
        launched.ProcessId.Should().Be(4242);
        launched.HandedOffToProcessId.Should().Be(4242);
        launched.Window.WindowHandle.Should().Be(0x20);
    }

    [Fact]
    public void Stub_launcher_handoff_respects_waitForWindowTitle()
    {
        WindowDescriptor existing = Window(100, 0x10, "Terminal", "WindowsTerminal");
        WindowDescriptor unrelatedNew = Window(5000, 0x15, "Update Notification", "Updater");
        WindowDescriptor targetWindow = Window(6000, 0x25, "Notes.txt - Notepad", "Notepad");

        FakeLaunchEnvironment env = new(
            _ => new FakeLaunchedProcess(id: 3002, exitCode: 0, exitAfterRefreshCount: 1),
            elapsed => elapsed switch
            {
                < 150 => [existing],
                < 450 => [existing, unrelatedNew],
                _ => [existing, unrelatedNew, targetWindow],
            });
        AppLauncher launcher = new(env);

        OperationResult result = launcher.Launch(
            @"C:\Windows\System32\notepad.exe",
            waitForWindowTitle: "Notes.txt",
            timeoutMs: 2_000);

        result.Success.Should().BeTrue();
        LaunchResult launched = result.Data.Should().BeOfType<LaunchResult>().Subject;
        launched.ProcessId.Should().Be(6000);
        launched.HandedOffToProcessId.Should().Be(6000);
        launched.Window.Title.Should().Be("Notes.txt - Notepad");
    }

    [Fact]
    public void Stub_launcher_exiting_with_nonzero_code_keeps_existing_error()
    {
        FakeLaunchEnvironment env = new(
            _ => new FakeLaunchedProcess(id: 3003, exitCode: 2, exitAfterRefreshCount: 1),
            _ => []);
        AppLauncher launcher = new(env);

        OperationResult result = launcher.Launch(@"C:\app\broken.exe", timeoutMs: 1_000);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("exited during startup with code 2");
    }

    [Fact]
    public void Stub_launcher_exiting_with_code_0_and_no_new_window_keeps_existing_error()
    {
        WindowDescriptor existing = Window(100, 0x10, "Terminal", "WindowsTerminal");
        FakeLaunchEnvironment env = new(
            _ => new FakeLaunchedProcess(id: 3004, exitCode: 0, exitAfterRefreshCount: 1),
            _ => [existing]);
        AppLauncher launcher = new(env);

        OperationResult result = launcher.Launch(@"C:\Windows\System32\notepad.exe", timeoutMs: 600);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("exited during startup with code 0 before a window appeared");
    }

    [Fact]
    public void Direct_launch_without_handoff_leaves_handedOffToProcessId_null()
    {
        WindowDescriptor ownWindow = Window(7001, 0x30, "Sample App", "SampleApp");
        FakeLaunchEnvironment env = new(
            _ => new FakeLaunchedProcess(id: 7001, exitCode: 0, exitAfterRefreshCount: -1),
            elapsed => elapsed >= 150 ? [ownWindow] : []);
        AppLauncher launcher = new(env);

        OperationResult result = launcher.Launch(@"C:\app\SampleApp.exe", timeoutMs: 1_000);

        result.Success.Should().BeTrue();
        LaunchResult launched = result.Data.Should().BeOfType<LaunchResult>().Subject;
        launched.ProcessId.Should().Be(7001);
        launched.HandedOffToProcessId.Should().BeNull();
    }

    private const string TerminalFamily = "Microsoft.WindowsTerminal_8wekyb3d8bbwe";
    private const uint AppExecLinkTag = 0x8000001B;
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static FakeLaunchEnvironment Stub(params WindowDescriptor[] appearing) => new(
        _ => new FakeLaunchedProcess(id: 3100, exitCode: 0, exitAfterRefreshCount: 1),
        elapsed => elapsed >= 150 ? appearing : []);

    private static JsonElement Data(OperationResult result) =>
        JsonSerializer.SerializeToElement(result.Data, WebJson);

    [Fact]
    public void Unrelated_window_opened_during_the_handoff_is_never_bound()
    {
        AppLauncher launcher = new(Stub(Window(5000, 0x41, "Salary review - private", "WINWORD")));

        OperationResult result = launcher.Launch(@"C:\app\stub.exe", timeoutMs: 600);

        result.Success.Should().BeFalse();
        JsonElement data = Data(result);
        data.GetProperty("code").GetString().Should().Be("handoff_unconfirmed");
        data.GetProperty("launched").GetBoolean().Should().BeTrue();
        data.GetProperty("retryable").GetBoolean().Should().BeFalse();
        JsonElement candidate = data.GetProperty("candidates").EnumerateArray().Should().ContainSingle().Subject;
        candidate.GetProperty("processId").GetInt32().Should().Be(5000);
        candidate.GetProperty("processName").GetString().Should().Be("WINWORD");
        candidate.GetProperty("windowHandle").GetInt64().Should().Be(0x41);
        candidate.EnumerateObject().Select(p => p.Name).Should()
            .BeEquivalentTo("processId", "processName", "windowHandle");
        data.GetRawText().Should().NotContain("Salary");
        result.Error.Should().NotContain("Salary")
            .And.Contain("was started").And.Contain("second").And.Contain("set_target");
    }

    [Fact]
    public void Unmatched_waitForWindowTitle_reports_the_new_windows_as_unconfirmed()
    {
        AppLauncher launcher = new(Stub(Window(5000, 0x41, "Other", "stub")));

        OperationResult result = launcher.Launch(
            @"C:\app\stub.exe", waitForWindowTitle: "Expected", timeoutMs: 600);

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be("handoff_unconfirmed");
    }

    [Fact]
    public void Window_title_containing_the_executable_name_is_bound()
    {
        AppLauncher launcher = new(Stub(Window(5100, 0x42, "Calculator", "ApplicationFrameHost")));

        OperationResult result = launcher.Launch(@"C:\Windows\System32\calc.exe", timeoutMs: 600);

        result.Data.Should().BeOfType<LaunchResult>().Which.ProcessId.Should().Be(5100);
    }

    [Fact]
    public void Execution_alias_binds_the_window_of_its_own_package()
    {
        FakeLaunchEnvironment env = new(
            _ => new FakeLaunchedProcess(id: 3101, exitCode: 0, exitAfterRefreshCount: 1),
            elapsed => elapsed switch
            {
                < 150 => [],
                < 450 => [Window(5000, 0x41, "Inbox", "olk")],
                _ => [Window(5000, 0x41, "Inbox", "olk"), Window(5200, 0x43, "PowerShell", "WindowsTerminal")],
            })
        {
            AliasFamily = TerminalFamily,
        };
        env.ProcessFamilies[5000] = "Microsoft.OutlookForWindows_8wekyb3d8bbwe";
        env.ProcessFamilies[5200] = TerminalFamily;
        AppLauncher launcher = new(env);

        OperationResult result = launcher.Launch(@"C:\alias\wt.exe", timeoutMs: 2_000);

        LaunchResult launched = result.Data.Should().BeOfType<LaunchResult>().Subject;
        launched.ProcessId.Should().Be(5200);
        launched.HandedOffToProcessId.Should().Be(5200);
    }

    [Theory]
    [InlineData(TerminalFamily, null)]
    [InlineData(null, TerminalFamily)]
    [InlineData(null, null)]
    public void Unreadable_package_identity_is_not_a_match(string? aliasFamily, string? processFamily)
    {
        FakeLaunchEnvironment appearing = new(
            _ => new FakeLaunchedProcess(id: 3102, exitCode: 0, exitAfterRefreshCount: 1),
            elapsed => elapsed >= 150 ? [Window(5200, 0x43, "PowerShell", "WindowsTerminal")] : [])
        {
            AliasFamily = aliasFamily,
        };
        if (processFamily is not null)
        {
            appearing.ProcessFamilies[5200] = processFamily;
        }

        OperationResult result = new AppLauncher(appearing).Launch(@"C:\alias\wt.exe", timeoutMs: 600);

        result.Success.Should().BeFalse();
        Data(result).GetProperty("code").GetString().Should().Be("handoff_unconfirmed");
    }

    [Fact]
    public void Alias_reparse_data_gives_the_package_family()
    {
        byte[] data = ReparseData(AppExecLinkTag, TerminalFamily, TerminalFamily + "!App", @"C:\x\wt.exe", "0");

        PackageIdentity.ParseAliasPackageFamily(data).Should().Be(TerminalFamily);
    }

    [Fact]
    public void Other_or_malformed_reparse_data_gives_nothing()
    {
        const uint symbolicLinkTag = 0xA000000C;
        byte[] alias = ReparseData(AppExecLinkTag, TerminalFamily);

        PackageIdentity.ParseAliasPackageFamily(ReparseData(symbolicLinkTag, TerminalFamily)).Should().BeNull();
        PackageIdentity.ParseAliasPackageFamily(alias.AsSpan(0, 20)).Should().BeNull();
        PackageIdentity.ParseAliasPackageFamily(alias.AsSpan(0, 6)).Should().BeNull();
        PackageIdentity.ParseAliasPackageFamily(ReparseData(AppExecLinkTag, string.Empty)).Should().BeNull();
    }

    private static byte[] ReparseData(uint tag, params string[] strings)
    {
        const int aliasVersion = 3;
        byte[] payload = Encoding.Unicode.GetBytes(string.Concat(strings.Select(s => s + "\0")));
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);
        writer.Write(tag);
        writer.Write((ushort)(payload.Length + sizeof(int)));
        writer.Write((ushort)0);
        writer.Write(aliasVersion);
        writer.Write(payload);
        writer.Flush();
        return stream.ToArray();
    }

    [Fact]
    public void Window_timeout_reports_the_still_running_process()
    {
        FakeLaunchEnvironment env = new(
            _ => new FakeLaunchedProcess(id: 3200, exitCode: 0, exitAfterRefreshCount: -1),
            _ => []);

        OperationResult result = new AppLauncher(env).Launch(@"C:\app\slow.exe", timeoutMs: 300);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("3200");
        JsonElement data = Data(result);
        data.GetProperty("code").GetString().Should().Be("window_timeout");
        data.GetProperty("processId").GetInt32().Should().Be(3200);
        data.GetProperty("stillRunning").GetBoolean().Should().BeTrue();
        data.GetProperty("retryable").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void Process_that_exits_as_the_timeout_expires_is_not_reported_as_running()
    {
        FakeLaunchEnvironment env = new(
            _ => new FakeLaunchedProcess(id: 3201, exitCode: 3, exitAfterRefreshCount: 4),
            _ => []);

        OperationResult result = new AppLauncher(env).Launch(@"C:\app\slow.exe", timeoutMs: 300);

        Data(result).GetProperty("code").GetString().Should().Be("exited_during_startup");
        Data(result).GetProperty("exitCode").GetInt32().Should().Be(3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Exit_during_startup_carries_its_code(int exitCode)
    {
        FakeLaunchEnvironment env = new(
            _ => new FakeLaunchedProcess(id: 3202, exitCode, exitAfterRefreshCount: 1),
            _ => []);

        OperationResult result = new AppLauncher(env).Launch(@"C:\app\broken.exe", timeoutMs: 300);

        JsonElement data = Data(result);
        data.GetProperty("code").GetString().Should().Be("exited_during_startup");
        data.GetProperty("processId").GetInt32().Should().Be(3202);
        data.GetProperty("exitCode").GetInt32().Should().Be(exitCode);
    }

    [Fact]
    public void Missing_executable_has_a_code()
    {
        FakeLaunchEnvironment env = new(_ => throw new InvalidOperationException(), _ => [])
        {
            ExecutableExists = false,
        };

        OperationResult result = new AppLauncher(env).Launch(@"C:\app\missing.exe");

        Data(result).GetProperty("code").GetString().Should().Be("executable_not_found");
    }

    [Fact]
    public void Start_failure_has_a_code()
    {
        FakeLaunchEnvironment env = new(_ => throw new Win32Exception(5), _ => []);

        OperationResult result = new AppLauncher(env).Launch(@"C:\app\denied.exe");

        result.Error.Should().Contain("Failed to start");
        Data(result).GetProperty("code").GetString().Should().Be("start_failed");
    }

    [Theory]
    [InlineData("Calculator", "calc", true)]
    [InlineData("Calculatrice", "calc", true)]
    [InlineData("Document - WT", "wt", true)]
    [InlineData("(wt) session", "wt", true)]
    [InlineData("Growth report", "wt", false)]
    [InlineData("Recalc sheet", "calc", false)]
    [InlineData("Build2wt", "wt", false)]
    public void Title_matches_only_when_a_word_starts_with_the_executable_name(
        string title, string executable, bool bound)
    {
        AppLauncher launcher = new(Stub(Window(5300, 0x44, title, "host")));

        OperationResult result = launcher.Launch($@"C:\app\{executable}.exe", timeoutMs: 600);

        result.Success.Should().Be(bound);
    }
}
