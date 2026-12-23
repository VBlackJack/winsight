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
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.E2E;

/// <summary>Starting a packaged application by its id, and acting on one window of a process.</summary>
[Trait("Category", "E2E")]
public class ApplicationWindowScenarioTests
{
    private const string SettingsAppId =
        "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
    private const string CharmapName = "charmap";
    private const string MainTitle = "Winsight Lab";
    private const string FrameTitle = "Winsight Lab - MDI";
    private const string DialogTitle = "Winsight Lab - MDI dialog";
    private const string DialogButtonId = "MdiDialogButton";
    private const int CaptureLimit = 200;
    private const int ContentElements = 5;
    private const int LaunchTimeoutMs = 30_000;

    [Fact]
    public void Settings_is_started_by_its_id_observed_and_closed()
    {
        AppLauncher launcher = new(new WindowDiscovery());
        ApplicationResolution resolution = launcher.ResolveApplication(SettingsAppId, _ => true);
        if (resolution.Match is not { } settings)
        {
            Assert.Skip("The application catalogue of this machine does not list the Settings application.");
            return;
        }

        OperationResult launched = launcher.Activate(settings, timeoutMs: LaunchTimeoutMs);
        launched.Success.Should().BeTrue(launched.Error);
        LaunchResult result = (LaunchResult)launched.Data!;
        OperationResult closed;
        try
        {
            // The content lives in a core window nested inside the frame.
            SceneCapture capture = new UiaSceneDriver().Capture(result.ProcessId, null, CaptureLimit);
            capture.Elements.Should().HaveCountGreaterThan(ContentElements);
        }
        finally
        {
            closed = launcher.CloseWindow(result.ProcessId, result.Window.WindowHandle);
        }

        closed.Success.Should().BeTrue(closed.Error);
    }

    [Fact]
    public void Character_map_is_started_by_its_executable_name_and_closed()
    {
        AppLauncher launcher = new(new WindowDiscovery());
        bool listed = false;
        ApplicationResolution resolution = launcher.ResolveApplication(CharmapName, entry =>
        {
            listed |= string.Equals(
                Path.GetFileNameWithoutExtension(entry.Executable), CharmapName, StringComparison.OrdinalIgnoreCase);
            return true;
        });
        if (resolution.Match is null && !listed)
        {
            Assert.Skip("The application catalogue of this machine does not list Character Map.");
            return;
        }
        resolution.Match.Should().NotBeNull(resolution.Failure?.Error);

        DirectoryInfo profiles = Directory.CreateTempSubdirectory();
        try
        {
            using JsonDocument answer = JsonDocument.Parse(LifecycleTool.LaunchApp(
                launcher, new SessionTarget(), new ApplicationProfiles(profiles.FullName),
                timeoutMs: LaunchTimeoutMs, app: CharmapName));
            answer.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(answer.RootElement.ToString());
            JsonElement data = answer.RootElement.GetProperty("data");
            int processId = data.GetProperty("processId").GetInt32();
            OperationResult closed;
            try
            {
                data.GetProperty("window").GetProperty("processName").GetString()
                    .Should().BeEquivalentTo(CharmapName);
                data.GetProperty("application").GetProperty("name").GetString()
                    .Should().Be(resolution.Match!.Name);
            }
            finally
            {
                closed = launcher.Close(processId, force: true);
            }
            closed.Success.Should().BeTrue(closed.Error);
        }
        finally
        {
            profiles.Delete(recursive: true);
        }
    }

    [Fact]
    public void One_of_two_windows_is_raised()
    {
        using WpfLabSession lab = Start();
        WindowDiscovery discovery = new();
        WindowDescriptor frame = Window(discovery, lab, FrameTitle);

        OperationResult result = new WindowManager().Apply(
            lab.ProcessId, WindowAction.Activate, windowHandle: frame.WindowHandle);

        result.Success.Should().BeTrue(result.Error);
        ((WindowStateResult)result.Data!).Foreground.Should().BeTrue();
        Window(discovery, lab, FrameTitle).IsForeground.Should().BeTrue();
    }

    [Fact]
    public void One_window_is_closed_while_the_process_lives()
    {
        using WpfLabSession lab = Start();
        WindowDiscovery discovery = new();
        WindowDescriptor dialog = Window(discovery, lab, DialogTitle);

        OperationResult result = new AppLauncher(discovery).CloseWindow(lab.ProcessId, dialog.WindowHandle);

        result.Success.Should().BeTrue(result.Error);
        ((WindowClosedResult)result.Data!).ProcessExited.Should().BeFalse();
        IReadOnlyList<WindowDescriptor> left = discovery.List(lab.ProcessId);
        left.Should().NotContain(w => w.WindowHandle == dialog.WindowHandle);
        left.Should().Contain(w => w.Title.Contains(MainTitle, StringComparison.Ordinal));
    }

    private static WindowDescriptor Window(WindowDiscovery discovery, WpfLabSession lab, string title) =>
        discovery.List(lab.ProcessId).Single(w => w.Title == title);

    private static WpfLabSession Start()
    {
        WpfLabSession lab = WpfLabSession.Start("--mdi");
        // The dialog opens last, after the main window has rendered.
        OperationResult opened = new ElementWaiter().Wait(
            lab.ProcessId, new ElementLocator(AutomationId: DialogButtonId), WaitCondition.Exists);
        if (!opened.Success)
        {
            lab.Dispose();
        }
        opened.Success.Should().BeTrue(opened.Error);
        return lab;
    }
}
