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
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Winsight.Mcp.Contract;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// Walks the schema of every registered tool: the validator must accept a
/// well-formed call to each of them, or a tool would be refused by mistake.
/// </summary>
public sealed class ArgumentContractSchemaTests
{
    private const int ToolCount = 71;

    [Fact]
    public void A_minimal_and_a_complete_call_of_every_tool_pass_unchanged()
    {
        using ServiceProvider provider = BuildServer();
        Tools(provider).Should().HaveCount(ToolCount);

        foreach (McpServerTool tool in Tools(provider))
        {
            JsonElement schema = tool.ProtocolTool.InputSchema;
            foreach (bool complete in new[] { false, true })
            {
                JsonObject call = (JsonObject)Sample(schema, complete)!;
                Dictionary<string, JsonElement> arguments = call.ToDictionary(
                    pair => pair.Key, pair => JsonSerializer.SerializeToElement(pair.Value));

                ContractResult result = ArgumentContract.Check(tool.ProtocolTool.Name, schema, arguments);

                result.Issues.Should().BeEmpty(because: $"{tool.ProtocolTool.Name} {call.ToJsonString()}");
                result.Changed.Should().BeFalse(because: tool.ProtocolTool.Name);
            }
        }
    }

    // What a caller must send inside an object. Adding a line here refuses calls
    // that omit it: give the member a default instead unless the call could only fail.
    private static readonly string[] RequiredNestedMembers =
    [
        "act_and_observe: step.action",
        "act_and_observe: step.region.height",
        "act_and_observe: step.region.width",
        "act_verified: request.action",
        "act_verified: request.expect",
        "act_verified: request.expect.kind",
        "act_verified: request.observation",
        "act_verified: request.target",
        "capture_screenshot: region.height",
        "capture_screenshot: region.width",
        "read_text_visually: region.height",
        "read_text_visually: region.width",
        "run_steps: steps[].action",
        "run_steps: steps[].region.height",
        "run_steps: steps[].region.width",
        "run_verified_steps: steps[].action",
        "run_verified_steps: steps[].expect",
        "run_verified_steps: steps[].expect.kind",
        "run_verified_steps: steps[].target",
        "save_app_profile: steps[].action",
        "save_app_profile: steps[].expect",
        "save_app_profile: steps[].expect.kind",
        "save_app_profile: steps[].target",
        "wait_any: conditions[].kind",
        "wait_for_visual_change: region.height",
        "wait_for_visual_change: region.width",
        "wait_for_visual_stable: region.height",
        "wait_for_visual_stable: region.width",
    ];

    [Fact]
    public void Required_nested_members_are_a_conscious_choice()
    {
        using ServiceProvider provider = BuildServer();
        List<string> found = [];
        foreach (McpServerTool tool in Tools(provider))
        {
            Collect(tool.ProtocolTool.InputSchema, tool.ProtocolTool.Name + ": ", string.Empty, found);
        }

        found.Should().BeEquivalentTo(RequiredNestedMembers);
    }

    // Each of these was bound, and the call worked, before arguments were checked.
    [Theory]
    [InlineData("read_text_visually", """{"region":{"width":400,"height":200}}""")]
    [InlineData("wait_for_visual_change", """{"region":{"width":400,"height":200}}""")]
    [InlineData("compare_visual_baseline", """{"baselineKey":"b","ignoreRegions":[{},{"x":1,"y":2,"width":3}]}""")]
    [InlineData("read_text_visually", """{"region":{"x":"+5","y":"007","width":"400","height":"200"}}""")]
    [InlineData("wait_for_visual_change", """{"threshold":".5","localThreshold":"+1.5"}""")]
    [InlineData("wait_any", """{"conditions":[{"kind":"element_exists","locator":{"name":"a","isEmpty":null}}]}""")]
    [InlineData("wait_any", """{"conditions":[{"kind":"element_exists","locator":{"name":"a","isEmpty":"no"}}]}""")]
    public void A_call_the_binder_accepted_is_not_refused(string name, string arguments)
    {
        using ServiceProvider provider = BuildServer();
        McpServerTool tool = Tools(provider).Single(candidate => candidate.ProtocolTool.Name == name);
        using JsonDocument call = JsonDocument.Parse(arguments);

        ContractResult result = ArgumentContract.Check(name, tool.ProtocolTool.InputSchema, Arguments(call));

        result.Issues.Should().BeEmpty();
    }

    [Fact]
    public void References_and_alternatives_are_followed()
    {
        using JsonDocument schema = JsonDocument.Parse("""
            {"type":"object","properties":{
              "a":{"$ref":"#/$defs/item"},
              "b":{"anyOf":[{"$ref":"#/$defs/item"},{"type":"null"}]},
              "c":{"oneOf":[{"type":"integer"},{"type":"null"}]}},
             "$defs":{"item":{"type":"object","properties":{"id":{"type":"integer"}},"required":["id"]}}}
            """);
        using JsonDocument good = JsonDocument.Parse("""{"a":{"id":1},"b":null,"c":2}""");
        using JsonDocument bad = JsonDocument.Parse("""{"a":{"idd":1},"b":{"id":"x"},"c":"y"}""");

        ArgumentContract.Check("t", schema.RootElement, Arguments(good)).Issues.Should().BeEmpty();
        ArgumentContract.Check("t", schema.RootElement, Arguments(bad)).Issues.Select(issue => issue.Path)
            .Should().BeEquivalentTo("a.idd", "a.id", "b.id", "c");
    }

    [Fact]
    public void Free_form_objects_are_not_inspected()
    {
        using JsonDocument schema = JsonDocument.Parse("""
            {"type":"object","properties":{"map":{"type":"object","additionalProperties":{"type":"string"}},"any":{"type":"object"}}}
            """);
        using JsonDocument call = JsonDocument.Parse("""{"map":{"x":"1"},"any":{"y":{"z":2}}}""");

        ArgumentContract.Check("t", schema.RootElement, Arguments(call)).Issues.Should().BeEmpty();
    }

    private static ServiceProvider BuildServer()
    {
        ServiceCollection services = new();
        Program.RegisterServices(services);
        Program.RegisterMcpServer(services);
        return services.BuildServiceProvider();
    }

    private static List<McpServerTool> Tools(ServiceProvider provider) =>
        provider.GetRequiredService<IOptions<McpServerOptions>>().Value.ToolCollection!.ToList();

    private static void Collect(JsonElement schema, string tool, string path, List<string> found)
    {
        if (schema.TryGetProperty("items", out JsonElement items))
        {
            Collect(items, tool, path + "[]", found);
        }
        if (!schema.TryGetProperty("properties", out JsonElement properties))
        {
            return;
        }
        if (path.Length > 0 && schema.TryGetProperty("required", out JsonElement required))
        {
            found.AddRange(required.EnumerateArray().Select(name => $"{tool}{path}.{name.GetString()}"));
        }
        foreach (JsonProperty property in properties.EnumerateObject())
        {
            Collect(property.Value, tool, path.Length == 0 ? property.Name : $"{path}.{property.Name}", found);
        }
    }

    private static Dictionary<string, JsonElement> Arguments(JsonDocument document) =>
        document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value);

    private static JsonNode? Sample(JsonElement schema, bool complete)
    {
        JsonElement declared = schema.GetProperty("type");
        string type = declared.ValueKind == JsonValueKind.Array
            ? declared.EnumerateArray().Select(item => item.GetString()!).First(item => item != "null")
            : declared.GetString()!;
        switch (type)
        {
            case "string":
                return JsonValue.Create("x");
            case "integer":
                return JsonValue.Create(1);
            case "number":
                return JsonValue.Create(1.5);
            case "boolean":
                return JsonValue.Create(true);
            case "array":
                return new JsonArray(Sample(schema.GetProperty("items"), complete));
            default:
                JsonObject result = [];
                if (!schema.TryGetProperty("properties", out JsonElement properties))
                {
                    return result;
                }
                HashSet<string?> required = schema.TryGetProperty("required", out JsonElement names)
                    ? names.EnumerateArray().Select(item => item.GetString()).ToHashSet()
                    : [];
                foreach (JsonProperty property in properties.EnumerateObject())
                {
                    if (complete || required.Contains(property.Name))
                    {
                        result[property.Name] = Sample(property.Value, complete);
                    }
                }
                return result;
        }
    }
}
