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
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// A call whose arguments do not match the tool's input schema must never run an
/// acting tool with part of what was asked silently dropped, and must say what
/// was wrong without repeating what was sent.
/// </summary>
public sealed class CallContractTests
{
    private const string Secret = "hunter2-secret";
    private const int NoSuchProcess = int.MaxValue - 1;

    [Fact]
    public async Task Unknown_argument_on_an_acting_tool_is_refused_before_the_body()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync("probe_act", $$"""{"name":"a","dryrun_":"{{Secret}}"}""");

        JsonElement data = Refusal(result, "unknown_argument");
        data.GetProperty("path").GetString().Should().Be("dryrun_");
        data.GetProperty("accepted").EnumerateArray().Select(item => item.GetString()).Should().Contain("name");
        ProbeTools.Invocations.Should().Be(0);
        Text(result).Should().NotContain(Secret);
    }

    [Fact]
    public async Task A_close_name_is_suggested()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync("probe_act", """{"name":"a","cont":1}""");

        JsonElement data = Refusal(result, "unknown_argument");
        data.GetProperty("suggestion").GetString().Should().Be("count");
        Error(result).Should().Contain("cont").And.Contain("count");
    }

    [Theory]
    [InlineData("""{"name":"a","request":{"target":"e1","expect":{"kind":"exists","kindd":"x"}}}""", "request.expect.kindd")]
    [InlineData("""{"name":"a","steps":[{"action":"click"},{"action":"click"},{"action":"click","dryRun":true}]}""", "steps[2].dryRun")]
    public async Task Nested_unknown_arguments_are_refused_with_their_path(string arguments, string path)
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync("probe_act", arguments);

        Refusal(result, "unknown_argument").GetProperty("path").GetString().Should().Be(path);
        ProbeTools.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task A_dry_run_inside_a_run_steps_step_is_refused()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync(
            "run_steps", $$"""{"steps":[{"action":"get_state","processId":{{NoSuchProcess}},"dryRun":true}]}""");

        Refusal(result, "unknown_argument").GetProperty("path").GetString().Should().Be("steps[0].dryRun");
    }

    [Fact]
    public async Task Unknown_argument_on_a_read_only_tool_runs_and_warns_after_an_unchanged_first_block()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        CallToolResult plain = await server.CallAsync("probe_read", """{"name":"a"}""");

        CallToolResult result = await server.CallAsync("probe_read", $$"""{"name":"a","cuont":"{{Secret}}"}""");

        result.IsError.Should().NotBeTrue();
        ProbeTools.Invocations.Should().Be(2);
        result.Content.Should().HaveCount(2);
        Text(result).Should().Be(Text(plain));
        string warningText = ((TextContentBlock)result.Content[1]).Text;
        warningText.Should().NotContain(Secret);
        using JsonDocument warning = JsonDocument.Parse(warningText);
        JsonElement body = warning.RootElement.GetProperty("warning");
        body.GetProperty("code").GetString().Should().Be("unknown_argument_ignored");
        body.GetProperty("path").GetString().Should().Be("cuont");
        body.GetProperty("suggestion").GetString().Should().Be("count");
    }

    [Fact]
    public async Task Meta_is_tolerated_at_the_top_level()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync("probe_act", """{"name":"a","_meta":{"x":1}}""");

        result.IsError.Should().NotBeTrue();
        ProbeTools.Invocations.Should().Be(1);
    }

    [Theory]
    [InlineData("""{}""", "name")]
    [InlineData("""{"name":"a","request":{"target":"e1","expect":{}}}""", "request.expect.kind")]
    public async Task A_missing_required_argument_is_named(string arguments, string path)
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync("probe_act", arguments);

        Refusal(result, "invalid_arguments").GetProperty("path").GetString().Should().Be(path);
        ProbeTools.Invocations.Should().Be(0);
    }

    [Theory]
    [InlineData("count", "\"12abc-hunter2-secret\"", "string")]
    [InlineData("count", "1.5", "number")]
    [InlineData("count", "null", "null")]
    [InlineData("ratio", "\"1,5\"", "string")]
    [InlineData("flag", "\"yes-hunter2-secret\"", "string")]
    [InlineData("flag", "1", "number")]
    [InlineData("values", "\"[\\\"hunter2-secret\\\"\"", "string")]
    [InlineData("request", "\"hunter2-secret\"", "string")]
    [InlineData("name", "{\"password\":\"hunter2-secret\"}", "object")]
    public async Task A_wrong_type_is_refused_with_the_json_type_only(string argument, string value, string received)
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();
        string name = argument == "name" ? string.Empty : "\"name\":\"a\",";

        CallToolResult result = await server.CallAsync("probe_act", "{" + name + $"\"{argument}\":{value}" + "}");

        JsonElement data = Refusal(result, "invalid_arguments");
        data.GetProperty("path").GetString().Should().Be(argument);
        data.GetProperty("received").GetString().Should().Be(received);
        data.GetProperty("expected").GetString().Should().NotBeNullOrEmpty();
        ProbeTools.Invocations.Should().Be(0);
        Text(result).Should().NotContain(Secret);
    }

    [Fact]
    public async Task A_value_only_the_binder_can_reject_is_still_invalid_arguments()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync("probe_act", """{"name":"a","count":99999999999}""");

        Refusal(result, "invalid_arguments");
        Text(result).Should().NotContain("99999999999");
        ProbeTools.Invocations.Should().Be(0);
    }

    [Theory]
    [InlineData("""{"Name":"a","COUNT":3}""", "[\"a\",3,0,false,null,null,null]")]
    [InlineData("""{"name":1152}""", "[\"1152\",0,0,false,null,null,null]")]
    [InlineData("""{"name":1.50}""", "[\"1.50\",0,0,false,null,null,null]")]
    [InlineData("""{"name":"a","count":"5","ratio":"1.5"}""", "[\"a\",5,1.5,false,null,null,null]")]
    [InlineData("""{"name":"a","flag":"true"}""", "[\"a\",0,0,true,null,null,null]")]
    [InlineData("""{"name":"a","values":"[1,2]"}""", "[\"a\",0,0,false,[1,2],null,null]")]
    [InlineData(
        """{"name":"a","steps":"[{\"action\":\"click\",\"index\":\"2\"}]"}""",
        "[\"a\",0,0,false,null,null,[{\"Action\":\"click\",\"Index\":2}]]")]
    [InlineData(
        """{"name":"a","request":{"Target":7,"expect":{"KIND":"exists"}}}""",
        "[\"a\",0,0,false,null,{\"Target\":\"7\",\"Expect\":{\"Kind\":\"exists\",\"Expected\":null}},null]")]
    public async Task Lossless_coercions_reach_the_body_with_the_intended_value(string arguments, string echoed)
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync("probe_act", arguments);

        result.IsError.Should().NotBeTrue(because: Text(result));
        Text(result).Should().Be(echoed);
    }

    [Fact]
    public async Task A_name_differing_by_case_is_unknown_when_the_exact_name_is_present()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync("probe_act", """{"name":"a","Name":"b"}""");

        Refusal(result, "unknown_argument").GetProperty("path").GetString().Should().Be("Name");
        ProbeTools.Invocations.Should().Be(0);
    }

    [Fact]
    public async Task A_list_of_launch_arguments_becomes_one_reported_command_line()
    {
        string? before = Environment.GetEnvironmentVariable(ToolAccessPolicy.DryRunVariable);
        Environment.SetEnvironmentVariable(ToolAccessPolicy.DryRunVariable, "1");
        try
        {
            await using InMemoryServer server = await InMemoryServer.StartAsync();

            CallToolResult result = await server.CallAsync(
                "launch_app", """{"path":"C:\\nowhere\\app.exe","arguments":["--open","a b",""]}""");

            const string CommandLine = "--open \"a b\" \"\"";
            using JsonDocument first = JsonDocument.Parse(Text(result));
            first.RootElement.GetProperty("data").GetProperty("preview").GetProperty("arguments")
                .GetString().Should().Be(CommandLine);
            result.Content.Should().HaveCount(2);
            using JsonDocument note = JsonDocument.Parse(((TextContentBlock)result.Content[1]).Text);
            note.RootElement.GetProperty("note").GetProperty("commandLine").GetString().Should().Be(CommandLine);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ToolAccessPolicy.DryRunVariable, before);
        }
    }

    [Fact]
    public async Task A_launch_argument_list_holding_a_non_string_is_refused()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        CallToolResult result = await server.CallAsync(
            "launch_app", """{"path":"C:\\nowhere\\app.exe","arguments":["a",1]}""");

        Refusal(result, "invalid_arguments").GetProperty("path").GetString().Should().Be("arguments");
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("with space")]
    [InlineData("")]
    [InlineData("say \"hi\"")]
    [InlineData("trailing\\")]
    [InlineData("dir with space\\")]
    [InlineData("a\\\\\"b")]
    [InlineData("tab\there")]
    public void Windows_reads_back_each_quoted_argument(string argument)
    {
        string[] arguments = [argument, "last"];

        string line = Contract.CommandLineQuoting.Join(arguments);

        Split("app.exe " + line).Skip(1).Should().Equal(arguments);
    }

    [Fact]
    public async Task A_refusal_is_recorded_in_the_trace()
    {
        string directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
        string? before = Environment.GetEnvironmentVariable(TraceRecorder.TraceDirectoryVariable);
        Environment.SetEnvironmentVariable(TraceRecorder.TraceDirectoryVariable, directory);
        try
        {
            await using InMemoryServer server = await InMemoryServer.StartAsync();

            await server.CallAsync("probe_act", $$"""{"name":"a","bogus":"{{Secret}}"}""");

            string trace = File.ReadAllText(Directory.GetFiles(directory, "*.jsonl").Single());
            trace.Should().Contain("\"toolName\":\"probe_act\"").And.Contain("\"isError\":true")
                .And.Contain("bogus").And.NotContain(Secret);
        }
        finally
        {
            Environment.SetEnvironmentVariable(TraceRecorder.TraceDirectoryVariable, before);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Recipes_never_ask_click_point_for_a_dry_run()
    {
        IEnumerable<string> steps = AgentRecipeCatalog.All.SelectMany(recipe => recipe.Steps);

        steps.Where(step => step.Contains("click_point", StringComparison.Ordinal)
                && step.Contains("dryRun", StringComparison.Ordinal))
            .Should().OnlyContain(step => step.StartsWith("run_steps dryRun=true", StringComparison.Ordinal));
    }

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    private static string Error(CallToolResult result)
    {
        using JsonDocument document = JsonDocument.Parse(Text(result));
        return document.RootElement.GetProperty("error").GetString()!;
    }

    private static JsonElement Refusal(CallToolResult result, string code)
    {
        result.IsError.Should().BeTrue(because: Text(result));
        using JsonDocument document = JsonDocument.Parse(Text(result));
        JsonElement root = document.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeFalse();
        root.GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace();
        JsonElement data = root.GetProperty("data");
        data.GetProperty("code").GetString().Should().Be(code);
        return data.Clone();
    }

    private static string[] Split(string commandLine)
    {
        IntPtr vector = CommandLineToArgvW(commandLine, out int count);
        vector.Should().NotBe(IntPtr.Zero);
        try
        {
            return Enumerable.Range(0, count)
                .Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(vector, i * IntPtr.Size))!)
                .ToArray();
        }
        finally
        {
            LocalFree(vector);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
