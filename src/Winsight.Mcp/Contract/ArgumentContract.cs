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

using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;

namespace Winsight.Mcp.Contract;

internal enum ContractIssueKind
{
    UnknownArgument,
    InvalidArgument,
    BrokenText,
}

/// <summary>
/// One mismatch between a call and the tool's input schema. It carries names and
/// JSON types only: argument values can hold typed text or secrets.
/// </summary>
internal sealed record ContractIssue(
    ContractIssueKind Kind,
    string Path,
    IReadOnlyList<string> Accepted,
    string? Expected = null,
    string? Received = null,
    string? Suggestion = null);

/// <summary>
/// The outcome of one check: the arguments to bind (a copy when
/// <see cref="Changed"/>), what did not match, and the command line built from
/// a list of launch arguments.
/// </summary>
internal sealed record ContractResult(
    Dictionary<string, JsonElement> Arguments,
    bool Changed,
    IReadOnlyList<ContractIssue> Issues,
    string? JoinedCommandLine);

/// <summary>
/// Checks tool arguments against the tool's input schema and applies the
/// coercions that lose nothing and that the SDK binder does not already do.
/// </summary>
internal static class ArgumentContract
{
    private const string MetaArgument = "_meta";
    // ElementLocator.IsEmpty is computed: the schema lists it, the binder ignores whatever is sent.
    private const string ComputedMember = "isEmpty";
    private const string LaunchTool = "launch_app";
    private const string LaunchArgumentsName = "arguments";
    private const string NullType = "null";
    private const string StringType = "string";
    private const string IntegerType = "integer";
    private const string NumberType = "number";
    private const string BooleanType = "boolean";
    private const string ObjectType = "object";
    private const string ArrayType = "array";
    private const int MaxReferenceHops = 16;
    private const int MaxSuggestionDistance = 2;
    private const int MaxEchoedNameLength = 64;

    public static ContractResult Check(string tool, JsonElement schema, IDictionary<string, JsonElement>? arguments)
    {
        Walk walk = new(tool, schema);
        Dictionary<string, JsonElement> call = arguments is null
            ? new(StringComparer.Ordinal)
            : new(arguments, StringComparer.Ordinal);
        JsonElement original = JsonSerializer.SerializeToElement(call);
        JsonElement result = walk.Visit(original, schema, path: string.Empty, required: true);
        if (walk.Changed)
        {
            call = result.EnumerateObject()
                .ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
        }

        return new ContractResult(call, walk.Changed, walk.Issues, walk.JoinedCommandLine);
    }

    private sealed class Walk(string tool, JsonElement root)
    {
        public List<ContractIssue> Issues { get; } = [];

        public bool Changed { get; private set; }

        public string? JoinedCommandLine { get; private set; }

        public JsonElement Visit(
            JsonElement value, JsonElement schema, string path, bool required, IReadOnlyList<string>? siblings = null)
        {
            schema = Resolve(schema);
            if (schema.ValueKind != JsonValueKind.Object)
            {
                return value;
            }

            if (Alternatives(schema) is { } alternatives)
            {
                return VisitAlternatives(value, alternatives, path, required, siblings);
            }

            HashSet<string> types = Types(schema);
            if (types.Count == 0)
            {
                return value;
            }

            switch (value.ValueKind)
            {
                case JsonValueKind.Object when types.Contains(ObjectType):
                    return VisitObject(value, schema, path);
                case JsonValueKind.Array when types.Contains(ArrayType):
                    return VisitArray(value, schema, path);
                case JsonValueKind.String when types.Contains(StringType):
                    return value;
                case JsonValueKind.String:
                    return VisitText(value, schema, types, path, required, siblings);
                case JsonValueKind.Number when types.Contains(NumberType) ||
                        (types.Contains(IntegerType) && IsIntegral(value.GetRawText())):
                    return value;
                case JsonValueKind.Number when OnlyAccepts(types, StringType):
                    Changed = true;
                    return JsonSerializer.SerializeToElement(value.GetRawText());
                case JsonValueKind.True or JsonValueKind.False when types.Contains(BooleanType):
                    return value;
                // An optional text, list or object sent as null binds today; a value type does not.
                case JsonValueKind.Null when types.Contains(NullType) ||
                        (!required && (types.Contains(StringType) || types.Contains(ArrayType) ||
                                       types.Contains(ObjectType))):
                    return value;
                default:
                    Mismatch(value, types, path, siblings);
                    return value;
            }
        }

        private JsonElement VisitText(
            JsonElement value,
            JsonElement schema,
            HashSet<string> types,
            string path,
            bool required,
            IReadOnlyList<string>? siblings)
        {
            string text = value.GetString()!;
            // The binder already reads numbers from text; only the shape is checked here.
            if ((types.Contains(NumberType) && BindsAs<double>(value)) ||
                (types.Contains(IntegerType) && BindsAs<long>(value)))
            {
                return value;
            }

            if (types.Contains(BooleanType) && text is "true" or "false")
            {
                Changed = true;
                return JsonSerializer.SerializeToElement(text == "true");
            }

            JsonElement parsed = default;
            bool isJson = (types.Contains(ArrayType) || types.Contains(ObjectType)) && TryParse(text, out parsed);
            // A list sent as text hides its own strings from the first pass.
            if (isJson && FindHalfSurrogate(JsonNode.Parse(text), path) is { } broken)
            {
                Issues.Add(new ContractIssue(ContractIssueKind.BrokenText, broken, []));
                return value;
            }

            if (isJson &&
                ((parsed.ValueKind == JsonValueKind.Array && types.Contains(ArrayType)) ||
                 (parsed.ValueKind == JsonValueKind.Object && types.Contains(ObjectType))))
            {
                Changed = true;
                return Visit(parsed, schema, path, required, siblings);
            }

            Mismatch(value, types, path, siblings);
            return value;
        }

        private JsonElement VisitArray(JsonElement value, JsonElement schema, string path)
        {
            if (!schema.TryGetProperty("items", out JsonElement items))
            {
                return value;
            }

            bool changedBefore = Changed;
            Changed = false;
            List<JsonElement> elements = value.EnumerateArray()
                .Select((element, index) => Visit(element, items, $"{path}[{index}]", required: true))
                .ToList();
            bool changedHere = Changed;
            Changed = changedBefore || changedHere;
            return changedHere ? JsonSerializer.SerializeToElement(elements) : value;
        }

        private JsonElement VisitObject(JsonElement value, JsonElement schema, string path)
        {
            // Dictionaries and untyped objects take any key, so there is nothing to compare with.
            if (!schema.TryGetProperty("properties", out JsonElement properties) ||
                (schema.TryGetProperty("additionalProperties", out JsonElement additional) &&
                 additional.ValueKind != JsonValueKind.False))
            {
                return value;
            }

            bool top = path.Length == 0;
            List<string> accepted = properties.EnumerateObject().Select(property => property.Name).ToList();
            HashSet<string> required = schema.TryGetProperty("required", out JsonElement names)
                ? names.EnumerateArray().Select(name => name.GetString()!).ToHashSet(StringComparer.Ordinal)
                : [];
            HashSet<string> present = value.EnumerateObject().Select(property => property.Name)
                .Where(accepted.Contains).ToHashSet(StringComparer.Ordinal);

            bool changedBefore = Changed;
            Changed = false;
            List<(string Name, JsonElement Value)> members = [];
            List<string> unknown = [];
            foreach (JsonProperty member in value.EnumerateObject())
            {
                string? canonical = accepted.Contains(member.Name, StringComparer.Ordinal) ? member.Name : null;
                if (canonical is null)
                {
                    canonical = accepted.FirstOrDefault(name =>
                        !present.Contains(name) && string.Equals(name, member.Name, StringComparison.OrdinalIgnoreCase));
                    if (canonical is not null)
                    {
                        present.Add(canonical);
                    }
                }

                if (canonical is null)
                {
                    if (!top || member.Name != MetaArgument)
                    {
                        unknown.Add(member.Name);
                    }
                    members.Add((member.Name, member.Value));
                    continue;
                }

                // The binder matches nested names whatever their case, but not parameter names.
                string name = top ? canonical : member.Name;
                Changed |= name != member.Name;
                JsonElement input = member.Value;
                if (top && tool == LaunchTool && canonical == LaunchArgumentsName && IsTextList(input))
                {
                    JoinedCommandLine = CommandLineQuoting.Join(input.EnumerateArray().Select(item => item.GetString()!));
                    input = JsonSerializer.SerializeToElement(JoinedCommandLine);
                    Changed = true;
                }

                if (canonical == ComputedMember)
                {
                    members.Add((name, input));
                    continue;
                }

                members.Add((name, Visit(
                    input, properties.GetProperty(canonical), Child(path, canonical), required.Contains(canonical), accepted)));
            }

            foreach (string name in unknown)
            {
                Issues.Add(new ContractIssue(
                    ContractIssueKind.UnknownArgument,
                    Child(path, Shorten(name)),
                    accepted,
                    Suggestion: Closest(name, accepted.Where(candidate => !present.Contains(candidate)))));
            }

            foreach (string name in accepted.Where(name => required.Contains(name) && !present.Contains(name)))
            {
                Issues.Add(new ContractIssue(
                    ContractIssueKind.InvalidArgument,
                    Child(path, name),
                    accepted,
                    Expected: Describe(Types(Resolve(properties.GetProperty(name))))));
            }

            bool changedHere = Changed;
            Changed = changedBefore || changedHere;
            return changedHere ? Rebuild(members) : value;
        }

        private JsonElement VisitAlternatives(
            JsonElement value,
            List<JsonElement> alternatives,
            string path,
            bool required,
            IReadOnlyList<string>? siblings)
        {
            List<ContractIssue>? closest = null;
            foreach (JsonElement alternative in alternatives)
            {
                Walk attempt = new(tool, root);
                JsonElement result = attempt.Visit(value, alternative, path, required, siblings);
                if (attempt.Issues.Count == 0)
                {
                    Changed |= attempt.Changed;
                    return result;
                }

                // Report against the branch that describes a value, not the "or null" one.
                if (closest is null && !Types(Resolve(alternative)).SetEquals([NullType]))
                {
                    closest = attempt.Issues;
                }
            }

            Issues.AddRange(closest ?? []);
            return value;
        }

        private void Mismatch(
            JsonElement value, HashSet<string> types, string path, IReadOnlyList<string>? siblings) =>
            Issues.Add(new ContractIssue(
                ContractIssueKind.InvalidArgument,
                path,
                siblings ?? [],
                Expected: Describe(types),
                Received: JsonType(value)));

        private JsonElement Resolve(JsonElement schema)
        {
            for (int hop = 0; hop < MaxReferenceHops; hop++)
            {
                if (schema.ValueKind != JsonValueKind.Object ||
                    !schema.TryGetProperty("$ref", out JsonElement reference) ||
                    reference.GetString() is not { } pointer || !pointer.StartsWith('#'))
                {
                    break;
                }

                JsonElement target = root;
                foreach (string segment in pointer[1..].Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    string key = segment.Replace("~1", "/", StringComparison.Ordinal)
                        .Replace("~0", "~", StringComparison.Ordinal);
                    if (target.ValueKind == JsonValueKind.Array && int.TryParse(key, out int index) &&
                        index >= 0 && index < target.GetArrayLength())
                    {
                        target = target[index];
                    }
                    else if (target.ValueKind != JsonValueKind.Object || !target.TryGetProperty(key, out target))
                    {
                        return default;
                    }
                }

                schema = target;
            }

            return schema;
        }
    }

    /// <summary>
    /// Where a string or a member name holds half a surrogate pair, or null. The
    /// parser accepts the escape; only decoding or rewriting it throws.
    /// </summary>
    internal static string? FindHalfSurrogate(JsonNode? node, string path)
    {
        // Rewriting is the test: it decodes every string, and unlike a walk it
        // accepts a repeated member name.
        if (node is null || CanBeRewritten(node))
        {
            return null;
        }

        try
        {
            IEnumerable<(string Path, JsonNode? Node)> children = node switch
            {
                JsonObject members => members.Select(member => (Child(path, Shorten(member.Key)), member.Value)),
                JsonArray elements => elements.Select((element, index) => ($"{path}[{index}]", element)),
                _ => [],
            };
            foreach ((string childPath, JsonNode? child) in children)
            {
                if (FindHalfSurrogate(child, childPath) is { } found)
                {
                    return found;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // A broken member name cannot be quoted: the object that holds it is named.
        }

        return path;
    }

    private static bool CanBeRewritten(JsonNode node)
    {
        try
        {
            using Utf8JsonWriter writer = new(Stream.Null);
            node.WriteTo(writer);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static List<JsonElement>? Alternatives(JsonElement schema) =>
        schema.TryGetProperty("anyOf", out JsonElement any) || schema.TryGetProperty("oneOf", out any)
            ? any.EnumerateArray().ToList()
            : null;

    private static HashSet<string> Types(JsonElement schema)
    {
        HashSet<string> types = new(StringComparer.Ordinal);
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return types;
        }

        if (!schema.TryGetProperty("type", out JsonElement declared))
        {
            if (schema.TryGetProperty("properties", out _))
            {
                types.Add(ObjectType);
            }
            return types;
        }

        if (declared.ValueKind == JsonValueKind.Array)
        {
            types.UnionWith(declared.EnumerateArray().Select(item => item.GetString()!));
        }
        else
        {
            types.Add(declared.GetString()!);
        }
        return types;
    }

    private static bool OnlyAccepts(HashSet<string> types, string type) =>
        types.Contains(type) && types.All(candidate => candidate == type || candidate == NullType);

    private static string Describe(HashSet<string> types) => string.Join('|', types);

    private static string JsonType(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => StringType,
        JsonValueKind.Number => NumberType,
        JsonValueKind.True or JsonValueKind.False => BooleanType,
        JsonValueKind.Object => ObjectType,
        JsonValueKind.Array => ArrayType,
        _ => NullType,
    };

    private static bool IsIntegral(string number) => number.AsSpan().IndexOfAny('.', 'e', 'E') < 0;

    // Asked of the binder's own options, so that no text it reads today is refused.
    private static bool BindsAs<T>(JsonElement value)
    {
        try
        {
            value.Deserialize<T>(McpJsonUtilities.DefaultOptions);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParse(string text, out JsonElement parsed)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            parsed = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            parsed = default;
            return false;
        }
    }

    private static bool IsTextList(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array &&
        value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String);

    // Written member by member so that repeated names reach the binder unchanged.
    private static JsonElement Rebuild(List<(string Name, JsonElement Value)> members)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            foreach ((string name, JsonElement value) in members)
            {
                writer.WritePropertyName(name);
                value.WriteTo(writer);
            }
            writer.WriteEndObject();
        }

        using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static string Child(string path, string name) => path.Length == 0 ? name : $"{path}.{name}";

    private static string Shorten(string name)
    {
        if (name.Length <= MaxEchoedNameLength)
        {
            return name;
        }

        // Never through a character: half a surrogate pair is echoed as U+FFFD.
        int length = char.IsHighSurrogate(name[MaxEchoedNameLength - 1])
            ? MaxEchoedNameLength - 1
            : MaxEchoedNameLength;
        return name[..length];
    }

    private static string? Closest(string name, IEnumerable<string> candidates)
    {
        if (name.Length > MaxEchoedNameLength)
        {
            return null;
        }

        string folded = Fold(name);
        return candidates
            .Select(candidate => (Candidate: candidate, Distance: Distance(folded, Fold(candidate))))
            .Where(scored => scored.Distance <= MaxSuggestionDistance && scored.Distance < scored.Candidate.Length / 2.0)
            .OrderBy(scored => scored.Distance)
            .Select(scored => scored.Candidate)
            .FirstOrDefault();
    }

    private static string Fold(string name) =>
        name.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

    private static int Distance(string left, string right)
    {
        int[] previous = Enumerable.Range(0, right.Length + 1).ToArray();
        int[] current = new int[right.Length + 1];
        for (int i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= right.Length; j++)
            {
                int substitution = previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitution, Math.Min(previous[j], current[j - 1]) + 1);
            }
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }
}
