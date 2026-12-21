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
        ServiceCollection services = new();
        Program.RegisterServices(services);
        Program.RegisterMcpServer(services);
        using ServiceProvider provider = services.BuildServiceProvider();
        McpServerOptions options = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;
        options.ToolCollection!.Count.Should().Be(ToolCount);

        foreach (McpServerTool tool in options.ToolCollection)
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
