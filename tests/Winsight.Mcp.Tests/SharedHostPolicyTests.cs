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

using System.Runtime.Versioning;
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Desktop;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>The process lists against frames, covered windows and starters.</summary>
[SupportedOSPlatform("windows")]
public sealed class SharedHostPolicyTests : IDisposable
{
    private readonly FrameDesktop _desktop = new();

    public void Dispose() => _desktop.Restore();

    [Theory]
    [InlineData("frame_content_unknown", true)]
    [InlineData("policy_denied", false)]
    public void A_frame_is_checked_before_it_is_closed_while_a_deny_list_is_set(string code, bool detached)
    {
        SessionTarget target = Launched();
        _desktop.Scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");
        _desktop.Detached = detached;
        ToolAccessPolicy.ReadProcessName = id => new ProcessNameReading(
            true, id == FrameDesktop.FramePid ? FrameDesktop.HostName : "keepass");

        JsonElement result = _desktop.Close(target);

        GuardrailScope.Code(result).Should().Be(code, result.ToString());
        _desktop.ClosePosted.Should().BeEmpty();
        if (detached)
        {
            result.GetProperty("error").GetString().Should().Contain("manage_window(action=\"restore\"");
            result.GetProperty("data").GetProperty("retryable").GetBoolean().Should().BeTrue();
        }
    }

    [Theory]
    [InlineData(WindowAction.Activate, true)]
    [InlineData(WindowAction.Restore, true)]
    [InlineData(WindowAction.Maximize, true)]
    [InlineData(WindowAction.Move, true)]
    [InlineData(WindowAction.Resize, true)]
    [InlineData(WindowAction.SetBounds, true)]
    [InlineData(WindowAction.Minimize, false)]
    public void A_window_left_on_screen_is_checked_against_the_deny_list(WindowAction action, bool checkedAfter)
    {
        _desktop.Scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");
        ToolAccessPolicy.ReadProcessName = id => new ProcessNameReading(
            true, id == FrameDesktop.FramePid ? FrameDesktop.HostName : "keepass");
        List<long> minimized = [];
        ManageWindowTool.MinimizeWindow = (_, _, handle) =>
        {
            minimized.Add(handle);
            return OperationResult.Ok();
        };
        OperationResult applied = OperationResult.OkWith(new WindowStateResult(
            FrameDesktop.Frame, FrameDesktop.Title, action.ToString(), WindowManager.StateNormal, 0, 0, 10, 10, true));

        OperationResult result = ManageWindowTool.CheckShown(
            new WindowManager(), FrameDesktop.FramePid, action, applied);

        result.Success.Should().Be(!checkedAfter);
        minimized.Should().HaveCount(checkedAfter ? 1 : 0);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("keepass", true)]
    public void The_title_of_an_empty_frame_is_withheld_only_while_a_deny_list_is_set(string? list, bool withheld)
    {
        SessionTarget target = new();
        target.Set(FrameDesktop.FramePid);
        _desktop.Scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, list);
        _desktop.Detached = true;

        (_, JsonElement windows) = Observe(target, includeOtherWindows: true);
        string listed = ListWindowsTool.RenderFor(
            _desktop.ListWindows(FrameDesktop.FramePid), target.Current, FrameDesktop.FramePid, includeTitles: true);

        windows.ToString().Contains(FrameDesktop.OtherTitle, StringComparison.Ordinal).Should().Be(!withheld);
        listed.Contains(FrameDesktop.OtherTitle, StringComparison.Ordinal).Should().Be(!withheld);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("keepass")]
    public void A_screen_copy_of_covered_windows_is_refused_under_any_process_list(string? denied)
    {
        _desktop.Scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, denied)
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, denied is null ? "calc" : null);

        ToolAccessPolicy.OccludedCaptureRefusal(CaptureSource.Screen, true)
            .Should().Contain("refused application").And.Contain("captureSource='window'");
    }

    [Theory]
    [InlineData(@"--processStart ""C:\Program Files\Vault\KeePass.exe""", false)]
    [InlineData(@"/run=C:\apps\keepass.EXE /quiet", false)]
    [InlineData(@"--exe=""C:\a b\keepass.exe""", false)]
    [InlineData(@"--processStart notkeepass.exe", true)]
    [InlineData(@"--profile keepass", true)]
    public void A_start_menu_entry_naming_a_denied_program_is_refused(string arguments, bool allowed)
    {
        _desktop.Scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass")
            .Set(ToolAccessPolicy.DryRunVariable, "1");
        AppLauncher launcher = new(_desktop, new StarterCatalog(arguments));

        JsonElement result = GuardrailScope.Parse(LifecycleTool.LaunchApp(
            launcher, new SessionTarget(),
            new ApplicationProfiles(Path.Combine(_desktop.Scope.Directory, "profiles")), app: "Starter"));
        JsonElement missed = GuardrailScope.Parse(LifecycleTool.LaunchApp(
            launcher, new SessionTarget(),
            new ApplicationProfiles(Path.Combine(_desktop.Scope.Directory, "profiles")), app: "Start"));

        result.GetProperty("success").GetBoolean().Should().Be(allowed, result.ToString());
        missed.GetProperty("data").GetProperty("candidates").GetArrayLength().Should().Be(allowed ? 1 : 0);
    }

    private sealed class StarterCatalog(string arguments) : IApplicationCatalog
    {
        public IReadOnlyList<InstalledApplication> List() =>
            [new("Starter", "starter-id", @"C:\apps\update.exe", arguments)];

        public string? PackagedExecutableName(InstalledApplication application) => null;
    }

    private SessionTarget Launched()
    {
        SessionTarget target = new();
        JsonElement result = _desktop.Launch(target);
        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        return target;
    }

    private static (List<long> Printed, JsonElement Windows) Observe(SessionTarget target, bool includeOtherWindows = false)
    {
        FakeDesktopReader reader = new();
        FakeDesktopPainter painter = new();
        reader.Windows.Add(Reading(FrameDesktop.OtherFrame, FrameDesktop.OtherTitle, new(400, 100, 300, 200)));
        reader.Windows.Add(Reading(FrameDesktop.Frame, FrameDesktop.Title, new(10, 100, 300, 200)));
        CallToolResult result = ObserveDesktopTool.Observe(
            new DesktopObserver(reader, painter), target,
            new DesktopHost(null, false, _ => { }), includeImage: !includeOtherWindows,
            includeOtherWindows: includeOtherWindows);
        JsonElement json = GuardrailScope.Parse(((TextContentBlock)result.Content[0]).Text);
        return (painter.Printed, json.GetProperty("data").GetProperty("windows"));
    }

    private static WindowReading Reading(long handle, string title, WindowBounds bounds) =>
        new(handle, FrameDesktop.FramePid, FrameDesktop.HostName, title, "ApplicationFrameWindow", bounds);
}
