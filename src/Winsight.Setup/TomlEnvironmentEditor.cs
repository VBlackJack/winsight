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
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace Winsight.Setup;

/// <summary>Sets environment variables of one MCP server by editing only their text in a Codex TOML file.</summary>
internal static class TomlEnvironmentEditor
{
    private const string ServersTable = "mcp_servers";
    private const string EnvKey = "env";

    /// <summary>Null when the entry uses a layout this editor does not handle.</summary>
    public static string? Apply(
        string input,
        string server,
        bool hasEnvironment,
        IReadOnlyList<KeyValuePair<string, string>> changes)
    {
        DocumentSyntax document = SyntaxParser.Parse(input);
        List<TableSyntaxBase> tables = document.Tables.Where(t => t is TableSyntax).ToList();
        string newline = input.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        TableSyntaxBase? envTable = tables.FirstOrDefault(t => Matches(t.Name, ServersTable, server, EnvKey));
        if (envTable is not null) return EditTable(input, envTable, changes, newline);

        TableSyntaxBase? entry = tables.FirstOrDefault(t => Matches(t.Name, ServersTable, server));
        if (entry is null) return null;
        if (entry.Items.FirstOrDefault(i => Matches(i.Key, EnvKey))?.Value is InlineTableSyntax inline)
        {
            return EditInlineTable(input, inline, changes);
        }
        if (hasEnvironment) return null;

        string separator = input.EndsWith('\n') ? newline : newline + newline;
        return input + separator + $"[{ServersTable}.{server}.{EnvKey}]" + newline +
            string.Concat(changes.Select(c => Assignment(c) + newline));
    }

    private static string EditTable(
        string input,
        TableSyntaxBase table,
        IReadOnlyList<KeyValuePair<string, string>> changes,
        string newline)
    {
        List<KeyValueSyntax> items = table.Items.ToList();
        (List<Splice> splices, List<KeyValuePair<string, string>> added) = ReplaceExisting(items, changes);
        if (added.Count > 0)
        {
            // After the line of the last assignment, so its trailing comment stays with it.
            SyntaxNode anchor = items.Count > 0 ? items[^1].Value! : table.Name!;
            int lineEnd = input.IndexOf('\n', anchor.Span.End.Offset);
            string text = string.Concat(added.Select(c => Assignment(c) + newline));
            splices.Add(lineEnd < 0
                ? new Splice(input.Length, 0, newline + text)
                : new Splice(lineEnd + 1, 0, text));
        }
        return Rewrite(input, splices);
    }

    private static string EditInlineTable(
        string input,
        InlineTableSyntax table,
        IReadOnlyList<KeyValuePair<string, string>> changes)
    {
        List<KeyValueSyntax> items = table.Items.Select(i => i.KeyValue!).ToList();
        (List<Splice> splices, List<KeyValuePair<string, string>> added) = ReplaceExisting(items, changes);
        if (added.Count > 0)
        {
            string text = string.Join(", ", added.Select(Assignment));
            splices.Add(items.Count > 0
                ? new Splice(items[^1].Value!.Span.End.Offset + 1, 0, ", " + text)
                : Replace(table, "{ " + text + " }"));
        }
        return Rewrite(input, splices);
    }

    private static (List<Splice>, List<KeyValuePair<string, string>>) ReplaceExisting(
        IReadOnlyList<KeyValueSyntax> items,
        IReadOnlyList<KeyValuePair<string, string>> changes)
    {
        List<Splice> splices = new();
        List<KeyValuePair<string, string>> added = new();
        foreach (KeyValuePair<string, string> change in changes)
        {
            KeyValueSyntax? item = items.FirstOrDefault(i => Matches(i.Key, change.Key));
            if (item?.Value is { } value) splices.Add(Replace(value, Literal(change.Value)));
            else added.Add(change);
        }
        return (splices, added);
    }

    private static bool Matches(KeySyntax? key, params string[] parts)
    {
        if (key is null) return false;
        IEnumerable<string?> actual = key.DotKeys.Select(d => Name(d.Key)).Prepend(Name(key.Key));
        return actual.SequenceEqual(parts, StringComparer.Ordinal);
    }

    private static string? Name(BareKeyOrStringValueSyntax? part) => part switch
    {
        BareKeySyntax bare => bare.Key?.Text,
        StringValueSyntax quoted => quoted.Value,
        _ => null,
    };

    // A JSON string literal is also a valid TOML basic string for the values written here.
    private static string Literal(string value) => JsonSerializer.Serialize(value);

    private static string Assignment(KeyValuePair<string, string> change) => change.Key + " = " + Literal(change.Value);

    private static Splice Replace(SyntaxNode node, string text) =>
        new(node.Span.Start.Offset, node.Span.End.Offset - node.Span.Start.Offset + 1, text);

    private static string Rewrite(string input, IEnumerable<Splice> splices) =>
        splices.OrderByDescending(s => s.Start)
            .Aggregate(input, (text, s) => text.Remove(s.Start, s.Length).Insert(s.Start, s.Text));

    private sealed record Splice(int Start, int Length, string Text);
}
