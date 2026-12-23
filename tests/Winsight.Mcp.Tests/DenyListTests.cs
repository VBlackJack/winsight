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
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class DenyListTests
{
    private const string Denied = "WINSIGHT_DENIED_PROCESS_NAMES";
    private const int FramePid = 999_999_970;
    private const int AppPid = 999_999_960;
    private const int GonePid = 999_999_950;

    private static readonly string Self = Process.GetCurrentProcess().ProcessName;

    [Theory]
    [InlineData("{0}")]
    [InlineData("other; {0}.EXE ")]
    [InlineData(" {0}.exe,other")]
    public void A_denied_name_wins_over_both_allow_lists(string list)
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(Denied, string.Format(System.Globalization.CultureInfo.InvariantCulture, list, Self.ToUpperInvariant()))
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, Self)
            .Set(ToolAccessPolicy.AllowedProcessIdsVariable, $"{Environment.ProcessId}");

        ToolAccessPolicy.TryAuthorizeProcess(Environment.ProcessId, out string error).Should().BeFalse();

        error.Should().Be($"policy_denied: Process {Environment.ProcessId} ({Self}) is denied by {Denied}.");
    }

    [Fact]
    public void A_process_that_is_not_running_is_not_denied_and_an_unreadable_one_is()
    {
        using GuardrailScope scope = new GuardrailScope().Set(Denied, "keepass");

        ToolAccessPolicy.TryAuthorizeProcess(GonePid, out _).Should().BeTrue();

        ToolAccessPolicy.ReadProcessName = _ => new ProcessNameReading(true, null);
        ToolAccessPolicy.TryAuthorizeProcess(GonePid, out string error).Should().BeFalse();
        error.Should().StartWith("policy_denied:");
    }

    [Theory]
    [InlineData("keepass", false)]
    [InlineData("calculator", true)]
    public void A_frame_host_is_denied_when_it_shows_a_denied_application(string hosted, bool allowed)
    {
        using GuardrailScope scope = new GuardrailScope().Set(Denied, "KeePass.exe");
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == FramePid ? "ApplicationFrameHost" : hosted);
        ToolAccessPolicy.HostedByFrame = _ => [AppPid];

        ToolAccessPolicy.TryAuthorizeProcess(FramePid, out string error).Should().Be(allowed, error);
    }

    [Fact]
    public void A_denied_executable_is_not_launched()
    {
        using GuardrailScope scope = new GuardrailScope().Set(Denied, "keepass");

        ToolAccessPolicy.TryAuthorizeLaunch(@"C:\apps\KeePass.exe", out string error).Should().BeFalse();
        ToolAccessPolicy.TryAuthorizeLaunch(@"C:\apps\notepad.exe", out _).Should().BeTrue();

        error.Should().StartWith("policy_denied:").And.Contain(Denied);
    }

    [Fact]
    public void The_allow_list_refusals_carry_the_prefix()
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, "nothing-allowed");

        ToolAccessPolicy.TryAuthorizeProcess(Environment.ProcessId, out string error).Should().BeFalse();

        error.Should().StartWith("policy_denied: ");
    }

    [Fact]
    public void Screen_capture_of_covered_windows_is_refused_while_the_list_is_set()
    {
        using GuardrailScope scope = new GuardrailScope().Set(Denied, "keepass");

        CallToolResult result = CaptureScreenshotTool.CaptureScreenshot(
            new WindowCapture(), new SessionTarget(), captureSource: "screen", allowOccluded: true,
            processId: Environment.ProcessId);

        JsonElement json = GuardrailScope.Parse(((TextContentBlock)result.Content[0]).Text);
        GuardrailScope.Code(json).Should().Be("policy_denied");
        json.GetProperty("error").GetString().Should().Contain("captureSource='window'");
        ToolAccessPolicy.OccludedCaptureRefusal(CaptureSource.Window, true).Should().BeNull();
        scope.Set(Denied, null);
        ToolAccessPolicy.OccludedCaptureRefusal(CaptureSource.Screen, true).Should().BeNull();
    }

    [Fact]
    public async Task Every_form_of_target_failure_carries_the_refusal_code()
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.AllowedProcessIdsVariable, "1");
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        string pid = $"{GonePid}";
        (string Tool, string Arguments)[] calls =
        [
            ("set_target", $$"""{"processId":{{pid}}}"""),
            ("click_element", $$"""{"processId":{{pid}},"automationId":"x"}"""),
            ("plan_steps", $$"""{"processId":{{pid}},"goal":"click"}"""),
            ("wait_any", $$"""{"processId":{{pid}},"conditions":[]}"""),
            ("observe_scene", $$"""{"processId":{{pid}}}"""),
            ("run_steps", $$"""{"processId":{{pid}},"steps":[{"action":"get_state","automationId":"x"}]}"""),
        ];

        foreach ((string tool, string arguments) in calls)
        {
            CallToolResult result = await server.CallAsync(tool, arguments);
            JsonElement json = GuardrailScope.Parse(((TextContentBlock)result.Content[0]).Text);

            GuardrailScope.Code(json).Should().Be("policy_denied", tool);
            json.GetProperty("data").GetProperty("retryable").GetBoolean().Should().BeFalse();
        }
    }

    [Fact]
    public void Other_target_errors_keep_their_payload()
    {
        AgentFailure.TargetRefused("No processId given.").Data.Should().BeNull();
        AgentFailure.TargetRefused("Process 1 is not running.").Data.Should().BeNull();
    }
}
