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
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class OwnHostGuardTests
{
    private const int HostPid = 999_999_940;
    private const string Code = "own_host_protected";

    private const string Steps = """[{"action":"click","automationId":"x"}]""";
    private const string VerifiedSteps =
        """[{"target":{"automationId":"x"},"action":"activate","expect":{"kind":"exists","locator":{"automationId":"x"}}}]""";

    // Arguments besides the process id of each tool that acts on a process.
    private static readonly Dictionary<string, string> Acting = new(StringComparer.Ordinal)
    {
        ["act_and_observe"] = @"""step"":{""action"":""click"",""automationId"":""x""}",
        ["click_and_wait"] = @"""automationId"":""x""",
        ["type_and_assert"] = @"""text"":""a"",""operator"":""equals""",
        ["run_app_profile"] = @"""name"":""missing""",
        ["drag"] = @"""sourceX"":1,""sourceY"":1,""targetX"":2,""targetY"":2",
        ["evaluate_javascript"] = @"""port"":1,""targetId"":""t"",""expression"":""1""",
        ["type_into_webview"] = @"""port"":1,""targetId"":""t"",""text"":""a""",
        ["select_file_dialog"] = @"""filePath"":""a.txt""",
        ["find_element_visually"] = @"""query"":""button"",""act"":""single""",
        ["click_element"] = @"""automationId"":""x""",
        ["click_point"] = @"""x"":1,""y"":1",
        ["scroll_point"] = @"""x"":1,""y"":1,""delta"":1",
        ["hover_point"] = @"""x"":1,""y"":1",
        ["type_text"] = @"""text"":""a""",
        ["send_key_chord"] = @"""chord"":""Ctrl+A""",
        ["select_item"] = @"""itemName"":""a""",
        ["hover_element"] = @"""automationId"":""x""",
        ["close_app"] = @"""force"":false",
        ["manage_window"] = @"""action"":""restore""",
        ["run_steps"] = $"\"steps\":{Steps}",
        ["run_verified_steps"] = $"\"steps\":{VerifiedSteps}",
        ["type_keys"] = @"""text"":""a""",
    };

    // Tools that are not read-only yet send nothing to the process.
    private static readonly string[] NotActing =
    [
        "compare_visual_baseline",
        "diagnose_pointer",
        "save_app_profile",
        "save_verified_history_as_profile",
        "set_target",
    ];

    // Takes its steps from a file: covered by its own test.
    private const string Replay = "replay_steps";

    [Fact]
    public async Task Replaying_recorded_actions_on_a_host_process_is_refused()
    {
        using GuardrailScope scope = new GuardrailScope().Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        scope.Set(TraceRecorder.TraceDirectoryVariable, scope.Directory);
        ToolAccessPolicy.IsOwnHost = id => id == HostPid;
        System.IO.Directory.CreateDirectory(scope.Directory);
        string trace = Path.Combine(scope.Directory, "replay.json");
        BatchReplay replay = new(
            DateTime.UtcNow, [new BatchStep("click", AutomationId: "x")], HostPid, true, null,
            new BatchResult(true, 0, 1, null, []));
        await File.WriteAllTextAsync(
            trace, JsonSerializer.Serialize(replay, Serialization.JsonOptions.Default),
            TestContext.Current.CancellationToken);
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync(Replay, JsonSerializer.Serialize(new { tracePath = trace }));

        ((TextContentBlock)result.Content[0]).Text.Should().Contain($"\"code\":\"{Code}\"");
    }

    [Fact]
    public void Every_tool_that_is_not_read_only_and_takes_a_process_id_is_listed()
    {
        IEnumerable<string> tools = typeof(Program).Assembly.GetTypes()
            .Where(type => type.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(method => method.GetCustomAttribute<McpServerToolAttribute>() is { ReadOnly: false } &&
                             method.GetParameters().Any(p => p.Name is "processId" or "hostProcessId"))
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()!.Name!);

        tools.Should().BeEquivalentTo(Acting.Keys.Concat(NotActing).Append(Replay));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_acting_tool_refuses_a_host_process(bool dryRun)
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DryRunVariable, dryRun ? "1" : null)
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.IsOwnHost = id => id == HostPid;
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        List<string> allowed = [];

        foreach ((string tool, string arguments) in Acting)
        {
            string id = tool is "evaluate_javascript" or "type_into_webview" ? "hostProcessId" : "processId";
            CallToolResult result = await server.CallAsync(tool, $"{{\"{id}\":{HostPid},{arguments}}}");
            string text = ((TextContentBlock)result.Content[0]).Text;
            if (!text.Contains($"\"code\":\"{Code}\"", StringComparison.Ordinal))
            {
                allowed.Add($"{tool}: {text}");
            }
        }

        allowed.Should().BeEmpty();
    }

    [Fact]
    public async Task Reads_and_set_target_stay_allowed_on_a_host_process()
    {
        using GuardrailScope scope = new GuardrailScope().Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.IsOwnHost = id => id == HostPid;
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        foreach (string tool in new[] { "set_target", "list_windows" })
        {
            CallToolResult result = await server.CallAsync(tool, $"{{\"processId\":{HostPid}}}");
            ((TextContentBlock)result.Content[0]).Text.Should().NotContain(Code);
        }
        new SessionTarget().TryResolve(HostPid, out _, out _).Should().BeTrue();
    }

    [Fact]
    public void A_batch_may_still_read_a_host_process()
    {
        using GuardrailScope scope = new GuardrailScope().Set(ToolAccessPolicy.AllowOwnHostVariable, null);
        ToolAccessPolicy.IsOwnHost = id => id == HostPid;

        ToolAccessPolicy.TryAuthorizeProcess(HostPid, out _).Should().BeTrue();
        ToolAccessPolicy.TryAuthorizeInput(HostPid, out string error).Should().BeFalse();
        error.Should().StartWith($"{Code}: process {HostPid} (").And.EndWith("hosts this server; input to it is blocked.");
    }

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    public void The_owner_can_lift_the_protection(string value)
    {
        using GuardrailScope scope = new GuardrailScope().Set(ToolAccessPolicy.AllowOwnHostVariable, value);
        ToolAccessPolicy.IsOwnHost = _ => true;

        ToolAccessPolicy.TryAuthorizeInput(HostPid, out _).Should().BeTrue();
        ToolAccessPolicy.IsOwnHostProtected.Should().BeFalse();
    }

    [Fact]
    public void A_drop_is_judged_like_an_input()
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessIdsVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, null)
            .Set(ToolAccessPolicy.DeniedProcessNamesVariable, null);
        ToolAccessPolicy.IsOwnHost = id => id == HostPid;

        ToolAccessPolicy.DropRecipientRefusal(HostPid).Should().StartWith(Code);
        ToolAccessPolicy.DropRecipientRefusal(0).Should().BeNull();
        ToolAccessPolicy.HasProcessLists.Should().BeFalse();
        scope.Set(ToolAccessPolicy.DeniedProcessNamesVariable, "keepass");
        ToolAccessPolicy.HasProcessLists.Should().BeTrue();
        ToolAccessPolicy.DropRecipientRefusal(0).Should().StartWith("policy_denied:");
    }
}
