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
using System.Text.Json.Nodes;
using FluentAssertions;
using Tomlyn;
using Tomlyn.Model;
using Winsight.Setup;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class ClientConfigurationTests
{
    private const string Executable = @"C:\Users\Example User\Programs\Winsight\winsight-mcp.exe";

    [Fact]
    public void Client_home_overrides_are_respected()
    {
        string[] names = ["CODEX_HOME", "CLAUDE_CONFIG_DIR", "GEMINI_CLI_HOME"];
        string?[] original = names.Select(Environment.GetEnvironmentVariable).ToArray();
        string fixture = Path.Combine(Path.GetTempPath(), "winsight-client-home");
        try
        {
            foreach (string name in names) Environment.SetEnvironmentVariable(name, fixture);
            Winsight.Setup.Program.ResolvePaths("codex,claude-code,gemini").Should().Equal(
                Path.Combine(fixture, "config.toml"), Path.Combine(fixture, ".claude.json"), Path.Combine(fixture, ".gemini", "settings.json"));
        }
        finally
        {
            for (int i = 0; i < names.Length; i++) Environment.SetEnvironmentVariable(names[i], original[i]);
        }
    }

    [Fact]
    public void Failed_manifest_write_rolls_back_the_client_registration()
    {
        string directory = Path.Combine(Path.GetTempPath(), "winsight-setup-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string client = Path.Combine(directory, "client.json");
            File.WriteAllText(client, "{ \"keep\": 7 }");
            byte[] original = File.ReadAllBytes(client);
            string manifest = Path.Combine(directory, "blocked.json");
            Directory.CreateDirectory(manifest);
            Action install = () => ClientConfiguration.Apply([client], Executable, manifestPath: manifest);
            install.Should().Throw<IOException>();
            File.ReadAllBytes(client).Should().Equal(original);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Install_is_idempotent_and_uninstall_preserves_other_settings(bool toml)
    {
        string original = toml ? "model = 'example'\n[mcp_servers.other]\ncommand = 'other.exe'\n" :
            "{\"theme\":\"dark\",\"mcpServers\":{\"other\":{\"command\":\"other.exe\"}}}";
        string installed = ClientConfiguration.Transform(original, Executable, toml);
        ClientConfiguration.Transform(installed, Executable, toml).Should().Be(installed);
        string removed = ClientConfiguration.Transform(installed, Executable, toml, remove: true);
        if (toml)
        {
            TomlTable model = TomlSerializer.Deserialize<TomlTable>(removed)!;
            model["model"].Should().Be("example");
            ((TomlTable)model["mcp_servers"]!).ContainsKey("other").Should().BeTrue();
            ((TomlTable)model["mcp_servers"]!).ContainsKey("winsight").Should().BeFalse();
        }
        else
        {
            JsonNode model = JsonNode.Parse(removed)!;
            model["theme"]!.GetValue<string>().Should().Be("dark");
            model["mcpServers"]!["other"]!["command"]!.GetValue<string>().Should().Be("other.exe");
            model["mcpServers"]!["winsight"].Should().BeNull();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Conflicting_registration_is_not_overwritten_or_removed(bool toml)
    {
        string input = ClientConfiguration.Transform("", "other.exe", toml);
        Action install = () => ClientConfiguration.Transform(input, Executable, toml);
        install.Should().Throw<InvalidDataException>();
        ClientConfiguration.Transform(input, Executable, toml, remove: true).Should().Be(input);
    }

    [Fact]
    public void Invalid_second_client_leaves_first_file_byte_exact()
    {
        string directory = Path.Combine(Path.GetTempPath(), "winsight-setup-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string first = Path.Combine(directory, "settings.json");
            string second = Path.Combine(directory, "config.toml");
            File.WriteAllText(first, "{ \"preserve\": 7 }");
            byte[] before = File.ReadAllBytes(first);
            File.WriteAllText(second, "not = [valid");
            Action install = () => ClientConfiguration.Apply([first, second], Executable);
            install.Should().Throw<Exception>();
            File.ReadAllBytes(first).Should().Equal(before);
            Directory.GetFiles(directory, "*.bak").Should().BeEmpty();
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Four_client_files_are_backed_up_and_removed_without_losing_other_entries()
    {
        string directory = Path.Combine(Path.GetTempPath(), "winsight-setup-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string[] paths = ["config.toml", "desktop.json", "code.json", "gemini.json"];
            paths = paths.Select(name => Path.Combine(directory, name)).ToArray();
            foreach (string path in paths) File.WriteAllText(path, path.EndsWith(".toml", StringComparison.Ordinal) ? "keep = 7" : "{\"keep\":7}");
            byte[][] originals = paths.Select(File.ReadAllBytes).ToArray();
            ClientConfiguration.Apply(paths, Executable);
            foreach (string path in paths) Directory.GetFiles(directory, Path.GetFileName(path) + ".winsight-*.bak").Should().ContainSingle();
            foreach (string path in paths) File.ReadAllText(path).Should().Contain("winsight");
            ClientConfiguration.Apply(paths, Executable, remove: true);
            foreach (string path in paths) File.ReadAllText(path).Should().Contain("keep").And.NotContain("winsight");
            for (int i = 0; i < paths.Length; i++)
                Directory.GetFiles(directory, Path.GetFileName(paths[i]) + ".winsight-*.bak")
                    .Select(File.ReadAllBytes).Should().Contain(bytes => bytes.SequenceEqual(originals[i]));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private const string YieldVariable = "WINSIGHT_YIELD_TO_USER_MS";
    private const string ProfileVariable = "WINSIGHT_TOOL_PROFILE";
    private static readonly string TomlCommand = "command = '" + Executable + "'";

    private static Dictionary<string, string> Requested(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    [Fact]
    public void Options_are_merged_into_an_existing_json_entry_and_nothing_else_changes()
    {
        string input = new JsonObject
        {
            ["theme"] = "dark",
            ["mcpServers"] = new JsonObject
            {
                ["winsight"] = new JsonObject
                {
                    ["command"] = Executable,
                    ["args"] = new JsonArray("--keep"),
                    ["timeout"] = 5,
                    ["env"] = new JsonObject { ["OTHER"] = "1", [ProfileVariable] = "full" },
                },
            },
        }.ToJsonString();

        string output = ClientConfiguration.Transform(input, Executable, toml: false,
            environment: Requested((ProfileVariable, "compact"), (YieldVariable, "3000")));

        JsonNode expected = JsonNode.Parse(input)!;
        expected["mcpServers"]!["winsight"]!["env"]![ProfileVariable] = "compact";
        expected["mcpServers"]!["winsight"]!["env"]![YieldVariable] = "3000";
        JsonNode.DeepEquals(JsonNode.Parse(output), expected).Should().BeTrue(output);
    }

    [Fact]
    public void Options_create_the_env_object_of_an_existing_json_entry()
    {
        string input = ClientConfiguration.Transform("", Executable, toml: false);

        string output = ClientConfiguration.Transform(input, Executable, toml: false,
            environment: Requested((YieldVariable, "3000")));

        JsonNode.Parse(output)!["mcpServers"]!["winsight"]!["env"]![YieldVariable]!.GetValue<string>().Should().Be("3000");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Repeating_the_same_options_leaves_the_text_untouched(bool toml)
    {
        Dictionary<string, string> requested = Requested((ProfileVariable, "compact"), (YieldVariable, "3000"));
        string installed = ClientConfiguration.Transform("", Executable, toml);
        string merged = ClientConfiguration.Transform(installed, Executable, toml, environment: requested);

        merged.Should().NotBe(installed);
        ClientConfiguration.Transform(merged, Executable, toml, environment: requested).Should().BeSameAs(merged);
        ClientConfiguration.Transform(merged, Executable, toml).Should().BeSameAs(merged);
    }

    [Theory]
    [InlineData("\"env\":5")]
    [InlineData("\"env\":[]")]
    [InlineData("\"env\":null")]
    public void An_env_that_is_not_a_json_object_is_refused(string env)
    {
        string input = "{\"mcpServers\":{\"winsight\":{\"command\":" + JsonValue.Create(Executable)!.ToJsonString() + "," + env + "}}}";
        Action merge = () => ClientConfiguration.Transform(input, Executable, toml: false,
            environment: Requested((YieldVariable, "3000")));
        merge.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void An_env_that_is_not_a_toml_table_is_refused()
    {
        string input = Lines("[mcp_servers.winsight]", TomlCommand, "env = 5");
        Action merge = () => ClientConfiguration.Transform(input, Executable, toml: true,
            environment: Requested((YieldVariable, "3000")));
        merge.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void A_toml_model_round_trip_would_drop_comments_and_blank_lines()
    {
        string input = Lines("# top", "model = 'x' # trailing", "", "[b]", "z = 1", "a = 2");

        string roundTrip = TomlSerializer.Serialize(TomlSerializer.Deserialize<TomlTable>(input)!);

        roundTrip.Should().NotContain("#", "this is why an existing entry is edited as text");
        roundTrip.Should().NotContain("\n\n");
        roundTrip.IndexOf("z =", StringComparison.Ordinal).Should().BeLessThan(
            roundTrip.IndexOf("a =", StringComparison.Ordinal), "key order is kept");
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Merging_into_a_toml_env_table_keeps_every_other_byte(string newline)
    {
        string input = Lines(
            "# top", "model = 'x' # trailing", "",
            "[mcp_servers.winsight] # header", TomlCommand, "",
            "[mcp_servers.winsight.env]", "# mine", ProfileVariable + " = 'full' # why", "OTHER = 'o'", "",
            "# next server", "[mcp_servers.other]", "command = 'o'").Replace("\n", newline, StringComparison.Ordinal);

        string output = ClientConfiguration.Transform(input, Executable, toml: true,
            environment: Requested((ProfileVariable, "compact"), (YieldVariable, "3000")));

        output.Should().Be(input
            .Replace("'full'", "\"compact\"", StringComparison.Ordinal)
            .Replace("OTHER = 'o'" + newline, "OTHER = 'o'" + newline + YieldVariable + " = \"3000\"" + newline, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("env = { OTHER = 'o' } # mine", "env = { OTHER = 'o', WINSIGHT_YIELD_TO_USER_MS = \"3000\" } # mine")]
    [InlineData("env = {} # mine", "env = { WINSIGHT_YIELD_TO_USER_MS = \"3000\" } # mine")]
    [InlineData("env = { WINSIGHT_YIELD_TO_USER_MS = '10' }", "env = { WINSIGHT_YIELD_TO_USER_MS = \"3000\" }")]
    public void Merging_into_a_toml_inline_env_keeps_every_other_byte(string before, string after)
    {
        string input = Lines("# top", "[mcp_servers.winsight]", TomlCommand, before);

        string output = ClientConfiguration.Transform(input, Executable, toml: true,
            environment: Requested((YieldVariable, "3000")));

        output.Should().Be(input.Replace(before, after, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Merging_appends_a_toml_env_table_when_the_entry_has_none(bool endsWithNewline)
    {
        string input = Lines("# top", "[mcp_servers.winsight]", TomlCommand, "", "[other]", "a = 1 # keep");
        input = endsWithNewline ? input : input.TrimEnd('\n');

        string output = ClientConfiguration.Transform(input, Executable, toml: true,
            environment: Requested((YieldVariable, "3000")));

        output.Should().StartWith(input);
        TomlTable model = TomlSerializer.Deserialize<TomlTable>(output)!;
        TomlTable entry = (TomlTable)((TomlTable)model["mcp_servers"]!)["winsight"]!;
        ((TomlTable)entry["env"]!)[YieldVariable].Should().Be("3000");
    }

    [Theory]
    [InlineData("[mcp_servers.winsight]\n{0}\nenv.OTHER = 'o'\n")]
    [InlineData("[mcp_servers]\nwinsight = {{ {0} }}\n")]
    public void A_toml_layout_that_cannot_be_edited_safely_is_refused(string layout)
    {
        string input = string.Format(CultureInfo.InvariantCulture, layout, TomlCommand);
        Action merge = () => ClientConfiguration.Transform(input, Executable, toml: true,
            environment: Requested((YieldVariable, "3000")));
        merge.Should().Throw<InvalidDataException>().WithMessage("*by hand*");
    }

    [Theory]
    [InlineData(false, "10000", true)]
    [InlineData(true, "10000", true)]
    [InlineData(false, "3000", false)]
    [InlineData(true, "3000", false)]
    public void A_yield_delay_is_never_lowered(bool toml, string configured, bool reported)
    {
        string installed = ClientConfiguration.Transform("", Executable, toml,
            environment: Requested((YieldVariable, configured)));
        List<string> kept = new();

        string output = ClientConfiguration.Transform(installed, Executable, toml,
            environment: Requested((YieldVariable, "3000")), kept: kept);

        output.Should().BeSameAs(installed);
        kept.Should().Equal(reported ? [YieldVariable] : Array.Empty<string>());
    }

    [Theory]
    [InlineData("10")]
    [InlineData("0")]
    [InlineData("soon")]
    public void A_shorter_or_disabled_yield_delay_is_raised(string configured)
    {
        string installed = ClientConfiguration.Transform("", Executable, toml: false,
            environment: Requested((YieldVariable, configured)));

        string output = ClientConfiguration.Transform(installed, Executable, toml: false,
            environment: Requested((YieldVariable, "3000")));

        JsonNode.Parse(output)!["mcpServers"]!["winsight"]!["env"]![YieldVariable]!.GetValue<string>().Should().Be("3000");
    }

    private static readonly string Commented = Lines(
        "# top", "model = 'x' # trailing", "", "",
        "[mcp_servers.other] # hdr", "command = 'o'  # why", "",
        "# about projects", "[projects.'C:\\a']", "trust = true", "# end");

    [Theory]
    [InlineData("\n", false)]
    [InlineData("\r\n", false)]
    [InlineData("\n", true)]
    public void Toml_install_appends_and_uninstall_gives_back_the_original_bytes(string newline, bool withOptions)
    {
        string original = Commented.Replace("\n", newline, StringComparison.Ordinal);
        Dictionary<string, string>? options = withOptions ? Requested((YieldVariable, "3000"), (ProfileVariable, "compact")) : null;

        string installed = ClientConfiguration.Transform(original, Executable, toml: true, environment: options);

        installed.Should().StartWith(original + newline + "[mcp_servers.winsight]" + newline);
        TomlTable model = TomlSerializer.Deserialize<TomlTable>(installed)!;
        TomlTable entry = (TomlTable)((TomlTable)model["mcp_servers"]!)["winsight"]!;
        entry["command"].Should().Be(Executable);
        entry.ContainsKey("env").Should().Be(withOptions);
        ClientConfiguration.Transform(installed, Executable, toml: true, remove: true).Should().Be(original);
    }

    [Fact]
    public void Toml_round_trip_of_a_file_without_final_newline_only_adds_one()
    {
        string original = "# only a comment";

        string installed = ClientConfiguration.Transform(original, Executable, toml: true);

        ClientConfiguration.Transform(installed, Executable, toml: true, remove: true).Should().Be(original + "\n");
    }

    [Fact]
    public void Apply_round_trip_keeps_the_byte_order_mark_and_line_endings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "winsight-setup-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string client = Path.Combine(directory, "config.toml");
            File.WriteAllText(client, Commented.Replace("\n", "\r\n", StringComparison.Ordinal), new UTF8Encoding(true));
            byte[] original = File.ReadAllBytes(client);
            ClientConfiguration.Apply([client], Executable);
            ClientConfiguration.Apply([client], Executable, remove: true);
            File.ReadAllBytes(client).Should().Equal(original);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Toml_uninstall_removes_only_the_winsight_tables()
    {
        string before = Lines("# top", "[a]", "x = 1", "");
        string winsight = Lines("[mcp_servers.winsight] # mine", "# inside", TomlCommand, "",
            "[mcp_servers.winsight.env]", "A = '1' # inside too");
        string after = Lines("", "# about b", "[b]", "y = 2 # keep");

        string output = ClientConfiguration.Transform(before + winsight + after, Executable, toml: true, remove: true);

        output.Should().Be(Lines("# top", "[a]", "x = 1") + after);
    }

    [Theory]
    [InlineData("[mcp_servers]\nwinsight = {{ {0} }}\n")]
    [InlineData("# c\n[mcp_servers.winsight]\n{0}\n[x]\n[mcp_servers]\n")]
    [InlineData("mcp_servers.winsight.{0}\n")]
    public void Toml_uninstall_never_fails_because_of_the_layout(string layout)
    {
        string input = string.Format(CultureInfo.InvariantCulture, layout, TomlCommand);

        string output = ClientConfiguration.Transform(input, Executable, toml: true, remove: true);

        output.Should().NotContain("winsight-mcp");
    }

    [Fact]
    public void Toml_install_reserializes_an_inline_server_table_without_comments()
    {
        string input = "mcp_servers = { other = { command = 'o#1' } }\n";

        string output = ClientConfiguration.Transform(input, Executable, toml: true);

        TomlTable servers = (TomlTable)TomlSerializer.Deserialize<TomlTable>(output)!["mcp_servers"]!;
        servers.Keys.Should().BeEquivalentTo("other", "winsight");
    }

    [Theory]
    [InlineData("# c\nmcp_servers = { other = { command = 'o' } }\n")]
    [InlineData("mcp_servers = { other = { command = 'o' } } # c\n")]
    [InlineData("mcp_servers = { other = { command = 'o' } }\n# c\n")]
    public void Toml_install_refuses_to_drop_comments(string input)
    {
        Action install = () => ClientConfiguration.Transform(input, Executable, toml: true,
            environment: Requested((YieldVariable, "3000")));

        install.Should().Throw<InvalidDataException>()
            .WithMessage("*by hand*[mcp_servers.winsight]*" + YieldVariable + "*");
    }

    [Fact]
    public void A_kept_yield_delay_is_announced_with_the_way_to_lower_it()
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);

        Winsight.Setup.Program.ReportKept([YieldVariable, YieldVariable], output);

        output.ToString().Should().Contain("not applied").And.Contain("edit " + YieldVariable)
            .And.Be(output.ToString().TrimEnd() + Environment.NewLine);
        output.ToString().Trim().Should().NotContain("\n");
    }
}
