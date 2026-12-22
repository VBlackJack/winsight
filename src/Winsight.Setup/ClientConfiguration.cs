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

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tomlyn;
using Tomlyn.Model;

namespace Winsight.Setup;

/// <summary>Edits only the Winsight registration, preserving other client settings.</summary>
public static class ClientConfiguration
{
    public const string ToolProfileVariable = "WINSIGHT_TOOL_PROFILE";
    public const string YieldToUserVariable = "WINSIGHT_YIELD_TO_USER_MS";

    private const string ServerName = "winsight";
    private const string EnvKey = "env";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// Returns the client settings with Winsight added or removed. An existing entry for the same
    /// executable only receives the requested environment variables; the input is returned as is
    /// when there is nothing to change.
    /// </summary>
    /// <param name="kept">Receives the variables whose configured value was larger and stayed.</param>
    public static string Transform(
        string input,
        string executable,
        bool toml,
        bool remove = false,
        IReadOnlyDictionary<string, string>? environment = null,
        ICollection<string>? kept = null)
    {
        return toml
            ? TransformToml(input, executable, remove, environment, kept)
            : TransformJson(input, executable, remove, environment, kept);
    }

    private static string TransformJson(
        string input,
        string executable,
        bool remove,
        IReadOnlyDictionary<string, string>? environment,
        ICollection<string>? kept)
    {
        JsonObject root = string.IsNullOrWhiteSpace(input) ? new() :
            JsonNode.Parse(input) as JsonObject ?? throw new InvalidDataException("Expected a JSON object.");
        JsonObject servers = root["mcpServers"] as JsonObject ??
            (root.ContainsKey("mcpServers") ? throw new InvalidDataException("Invalid mcpServers object.") : new());
        JsonNode? existing = servers[ServerName];
        if (existing is not null)
        {
            string? command = existing["command"]?.GetValue<string>();
            if (!string.Equals(command, executable, StringComparison.OrdinalIgnoreCase))
            {
                if (remove) return input;
                throw new InvalidDataException("Another Winsight registration already exists. Remove it in the client before retrying.");
            }
            if (!remove)
            {
                if (environment is not { Count: > 0 } || !MergeJson((JsonObject)existing, environment, kept)) return input;
            }
            else servers.Remove(ServerName);
        }
        else if (remove) return input;
        else
        {
            JsonObject entry = new() { ["command"] = executable, ["args"] = new JsonArray() };
            if (environment is { Count: > 0 })
            {
                JsonObject env = new();
                foreach ((string key, string value) in environment.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    env[key] = value;
                }
                entry["env"] = env;
            }
            servers[ServerName] = entry;
        }
        if (root["mcpServers"] is null) root["mcpServers"] = servers;
        return root.ToJsonString(JsonOptions) + Environment.NewLine;
    }

    private static string TransformToml(
        string input,
        string executable,
        bool remove,
        IReadOnlyDictionary<string, string>? environment,
        ICollection<string>? kept)
    {
        TomlTable root = TomlSerializer.Deserialize<TomlTable>(input) ?? new();
        TomlTable servers = root.TryGetValue("mcp_servers", out object? value)
            ? value as TomlTable ?? throw new InvalidDataException("Invalid mcp_servers table.") : new();
        if (servers.TryGetValue(ServerName, out object? existing))
        {
            string? command = existing is TomlTable table && table.TryGetValue("command", out object? raw) ? raw as string : null;
            if (!string.Equals(command, executable, StringComparison.OrdinalIgnoreCase))
            {
                if (remove) return input;
                throw new InvalidDataException("Another Winsight registration already exists. Remove it in Codex before retrying.");
            }
            // An existing entry is edited as text: serializing the model would drop every comment.
            if (!remove) return environment is { Count: > 0 } ? MergeToml(input, root, (TomlTable)existing, environment, kept) : input;
            servers.Remove(ServerName);
            root["mcp_servers"] = servers;
            // Uninstall never fails on a layout: what cannot be cut out as text is serialized again.
            string? trimmed = TomlEntryEditor.Remove(input, ServerName);
            return trimmed is not null && ReadsBackAs(trimmed, root) ? trimmed : TomlSerializer.Serialize(root);
        }
        else if (remove) return input;
        else
        {
            TomlTable entry = new() { ["command"] = executable, ["args"] = new TomlArray() };
            if (environment is { Count: > 0 })
            {
                TomlTable env = new();
                foreach ((string key, string val) in environment.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    env[key] = val;
                }
                entry["env"] = env;
            }
            servers[ServerName] = entry;
            root["mcp_servers"] = servers;
            return string.IsNullOrWhiteSpace(input)
                ? TomlSerializer.Serialize(root)
                : InstallToml(input, root, executable, environment);
        }
    }

    private static string InstallToml(
        string input,
        TomlTable root,
        string executable,
        IReadOnlyDictionary<string, string>? environment)
    {
        List<KeyValuePair<string, string>> variables =
            environment?.OrderBy(p => p.Key, StringComparer.Ordinal).ToList() ?? [];
        string appended = TomlEntryEditor.Append(input, ServerName, executable, variables);
        if (ReadsBackAs(appended, root)) return appended;

        if (!TomlEntryEditor.HasComments(input)) return TomlSerializer.Serialize(root);
        throw new InvalidDataException(
            "Winsight cannot be added to this file without dropping its comments. Add this entry by hand:\n" +
            TomlEntryEditor.Append(string.Empty, ServerName, executable, variables).TrimStart());
    }

    // An empty server table and an absent one configure the same thing.
    private static bool ReadsBackAs(string output, TomlTable expected)
    {
        try
        {
            return Canonical(output) == Canonical(TomlSerializer.Serialize(expected));
        }
        catch (TomlException)
        {
            return false;
        }

        static string Canonical(string toml)
        {
            TomlTable model = TomlSerializer.Deserialize<TomlTable>(toml) ?? new();
            if (model.TryGetValue("mcp_servers", out object? value) && value is TomlTable { Count: 0 })
            {
                model.Remove("mcp_servers");
            }
            return TomlSerializer.Serialize(model);
        }
    }

    private static bool MergeJson(
        JsonObject entry,
        IReadOnlyDictionary<string, string> requested,
        ICollection<string>? kept)
    {
        JsonObject env = !entry.TryGetPropertyValue(EnvKey, out JsonNode? node) ? new() :
            node as JsonObject ?? throw new InvalidDataException("The env of the Winsight entry is not an object.");
        List<KeyValuePair<string, string>> changes = SelectChanges(
            env.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value?.ToString())), requested, kept);
        foreach ((string name, string value) in changes)
        {
            env[name] = value;
        }
        if (node is null) entry[EnvKey] = env;
        return changes.Count > 0;
    }

    private static string MergeToml(
        string input,
        TomlTable root,
        TomlTable entry,
        IReadOnlyDictionary<string, string> requested,
        ICollection<string>? kept)
    {
        TomlTable? env = !entry.TryGetValue(EnvKey, out object? raw) ? null :
            raw as TomlTable ?? throw new InvalidDataException("The env of the Winsight entry is not a table.");
        List<KeyValuePair<string, string>> changes = SelectChanges(
            env?.Select(p => new KeyValuePair<string, string?>(p.Key, Convert.ToString(p.Value, CultureInfo.InvariantCulture))) ?? [],
            requested,
            kept);
        if (changes.Count == 0) return input;

        string? output = TomlEntryEditor.SetEnvironment(input, ServerName, env is not null, changes);
        TomlTable expected = env ?? new TomlTable();
        foreach ((string name, string value) in changes)
        {
            expected[name] = value;
        }
        if (env is null) entry[EnvKey] = expected;

        // Never write a text edit that does not read back as exactly the intended settings.
        if (output is null || !ReadsBackAs(output, root))
        {
            throw new InvalidDataException(
                "The Winsight entry is laid out in a way setup cannot edit safely. Set these variables in its env by hand: " +
                string.Join(", ", changes.Select(c => c.Key + "=" + c.Value)) + ".");
        }
        return output;
    }

    private static List<KeyValuePair<string, string>> SelectChanges(
        IEnumerable<KeyValuePair<string, string?>> current,
        IReadOnlyDictionary<string, string> requested,
        ICollection<string>? kept)
    {
        List<KeyValuePair<string, string?>> configured = current.ToList();
        List<KeyValuePair<string, string>> changes = new();
        foreach ((string key, string value) in requested.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            // Windows environment variable names ignore case: two spellings would collide.
            KeyValuePair<string, string?> match = configured.FirstOrDefault(
                p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (match.Key is not null && match.Value == value) continue;

            // A person who asked for a longer quiet delay keeps it.
            if (key == YieldToUserVariable &&
                long.TryParse(match.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long present) &&
                long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long wanted) &&
                present >= wanted)
            {
                if (present > wanted) kept?.Add(key);
                continue;
            }
            changes.Add(new(match.Key ?? key, value));
        }
        return changes;
    }

    /// <summary>Prepare all edits before writing; preserve backups and roll back only unchanged writes.</summary>
    public static void Apply(
        IReadOnlyList<string> paths,
        string executable,
        bool remove = false,
        string? manifestPath = null,
        IReadOnlyDictionary<string, string>? environment = null,
        ICollection<string>? kept = null)
    {
        List<Edit> edits = new();
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            byte[]? original = File.Exists(path) ? File.ReadAllBytes(path) : null;
            // A byte order mark the person's editor wrote goes back in front of the new text.
            byte[] mark = original is not null && original.AsSpan().StartsWith(Encoding.UTF8.Preamble)
                ? Encoding.UTF8.GetPreamble()
                : [];
            string input = original is null ? string.Empty : new UTF8Encoding(false, true).GetString(original).TrimStart('\uFEFF');
            string output = Transform(input, executable, path.EndsWith(".toml", StringComparison.OrdinalIgnoreCase), remove, environment, kept);
            if (input != output) edits.Add(new Edit(path, original, [.. mark, .. Encoding.UTF8.GetBytes(output)]));
        }
        if (manifestPath is not null && !remove)
        {
            byte[]? previousBytes = File.Exists(manifestPath) ? File.ReadAllBytes(manifestPath) : null;
            string[] previous = previousBytes is null ? [] : JsonSerializer.Deserialize<string[]>(previousBytes) ?? [];
            byte[] updated = JsonSerializer.SerializeToUtf8Bytes(previous.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase));
            edits.Add(new Edit(manifestPath, previousBytes, updated));
        }
        List<Edit> completed = new();
        try
        {
            foreach (Edit edit in edits)
            {
                Write(edit.Path, edit.Original, edit.Updated);
                completed.Add(edit);
            }
        }
        catch
        {
            foreach (Edit edit in completed.AsEnumerable().Reverse())
            {
                // Never overwrite a newer edit made by the client during rollback.
                if (File.Exists(edit.Path) && File.ReadAllBytes(edit.Path).AsSpan().SequenceEqual(edit.Updated))
                {
                    if (edit.Original is null) File.Delete(edit.Path);
                    else Write(edit.Path, edit.Updated, edit.Original);
                }
            }
            throw;
        }
    }

    private static void Write(string path, byte[]? expected, byte[] updated)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".winsight-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, updated);
            if (expected is null) File.Move(temporary, path, overwrite: false);
            else
            {
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
                    throw new IOException("Client configuration changed during setup. Close the client and retry.");
                File.Replace(temporary, path, path + ".winsight-" + Guid.NewGuid().ToString("N") + ".bak");
            }
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private sealed record Edit(string Path, byte[]? Original, byte[] Updated);
}
