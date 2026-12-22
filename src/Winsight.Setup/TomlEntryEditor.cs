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

/// <summary>Edits one MCP server of a Codex TOML file as text, so comments and layout survive.</summary>
internal static class TomlEntryEditor
{
    private const string ServersTable = "mcp_servers";
    private const string EnvKey = "env";

    /// <summary>Adds the server tables after the existing text, separated by one blank line.</summary>
    public static string Append(
        string input,
        string server,
        string executable,
        IReadOnlyList<KeyValuePair<string, string>> environment)
    {
        string newline = NewLineOf(input);
        List<string> lines = new()
        {
            $"[{ServersTable}.{server}]",
            "command = " + Literal(executable),
            "args = []",
        };
        if (environment.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add($"[{ServersTable}.{server}.{EnvKey}]");
            lines.AddRange(environment.Select(Assignment));
        }
        return input + Separator(input, newline) + string.Join(newline, lines) + newline;
    }

    /// <summary>
    /// Cuts the tables of the server, and the blank line before them. Comments after their last
    /// assignment stay, since they introduce what follows. Null when there is no such table.
    /// </summary>
    public static string? Remove(string input, string server)
    {
        List<Splice> cuts = new();
        bool previousWasRemoved = false;
        foreach (TableSyntaxBase table in SyntaxParser.Parse(input).Tables)
        {
            if (!StartsWith(table.Name, ServersTable, server))
            {
                previousWasRemoved = false;
                continue;
            }
            int start = LineStart(input, table.Name!.Span.Start.Offset);
            SyntaxNode last = table.Items.ChildrenCount > 0 ? table.Items.Last().Value! : table.Name;
            int lineEnd = input.IndexOf('\n', last.Span.End.Offset);
            int end = lineEnd < 0 ? input.Length : lineEnd + 1;
            if (previousWasRemoved)
            {
                // Sub-tables that follow each other go in one piece, with what separates them.
                start = cuts[^1].Start;
                cuts.RemoveAt(cuts.Count - 1);
            }
            else if (start > 0)
            {
                int previous = LineStart(input, start - 1);
                if (string.IsNullOrWhiteSpace(input[previous..start])) start = previous;
            }
            cuts.Add(new Splice(start, end - start, string.Empty));
            previousWasRemoved = true;
        }
        return cuts.Count == 0 ? null : Rewrite(input, cuts);
    }

    public static bool HasComments(string input) => HasComments(SyntaxParser.Parse(input));

    /// <summary>Null when the entry uses a layout this editor does not handle.</summary>
    public static string? SetEnvironment(
        string input,
        string server,
        bool hasEnvironment,
        IReadOnlyList<KeyValuePair<string, string>> changes)
    {
        DocumentSyntax document = SyntaxParser.Parse(input);
        List<TableSyntaxBase> tables = document.Tables.Where(t => t is TableSyntax).ToList();
        string newline = NewLineOf(input);

        TableSyntaxBase? envTable = tables.FirstOrDefault(t => Matches(t.Name, ServersTable, server, EnvKey));
        if (envTable is not null) return EditTable(input, envTable, changes, newline);

        TableSyntaxBase? entry = tables.FirstOrDefault(t => Matches(t.Name, ServersTable, server));
        if (entry is null) return null;
        if (entry.Items.FirstOrDefault(i => Matches(i.Key, EnvKey))?.Value is InlineTableSyntax inline)
        {
            return EditInlineTable(input, inline, changes);
        }
        if (hasEnvironment) return null;

        return input + Separator(input, newline) + $"[{ServersTable}.{server}.{EnvKey}]" + newline +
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

    private static string NewLineOf(string input) =>
        input.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static string Separator(string input, string newline) =>
        input.Length == 0 || input.EndsWith('\n') ? newline : newline + newline;

    private static int LineStart(string input, int offset) =>
        offset == 0 ? 0 : input.LastIndexOf('\n', offset - 1) + 1;

    private static bool HasComments(SyntaxNode node)
    {
        if ((node.LeadingTrivia?.Any(t => t.Kind == TokenKind.Comment) ?? false) ||
            (node.TrailingTrivia?.Any(t => t.Kind == TokenKind.Comment) ?? false))
        {
            return true;
        }
        for (int i = 0; i < node.ChildrenCount; i++)
        {
            if (node.GetChild(i) is { } child && HasComments(child)) return true;
        }
        return false;
    }

    private static bool StartsWith(KeySyntax? key, params string[] parts) =>
        key is not null && Parts(key).Take(parts.Length).SequenceEqual(parts, StringComparer.Ordinal);

    private static IEnumerable<string?> Parts(KeySyntax key) =>
        key.DotKeys.Select(d => Name(d.Key)).Prepend(Name(key.Key));

    private static bool Matches(KeySyntax? key, params string[] parts)
    {
        return key is not null && Parts(key).SequenceEqual(parts, StringComparer.Ordinal);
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
