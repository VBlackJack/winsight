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
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A profile saved from the session history never holds a typed text.</summary>
public sealed class TypedTextProfileTests : IDisposable
{
    private const string Secret = "hunter2-secret";
    private const string ProfileName = "typed";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
    private readonly TruthHarness _harness = new();
    // The stop switch of the person must not decide these tests.
    private readonly GuardrailScope _scope = new();
    private readonly ApplicationProfiles _profiles;

    public TypedTextProfileTests() => _profiles = new ApplicationProfiles(_directory);

    public void Dispose()
    {
        _scope.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("value")]
    [InlineData("value_contains")]
    public async Task An_expected_equal_to_the_typed_text_becomes_a_parameter(string kind)
    {
        await TypeSecret(new SceneExpectation(kind, Secret), shown: Secret);

        JsonElement saved = Save();

        saved.GetProperty("success").GetBoolean().Should().BeTrue(saved.ToString());
        saved.GetProperty("data").TryGetProperty("skippedSteps", out _).Should().BeFalse();
        ProfileStep step = _profiles.Load(ProfileName).Steps.Should().ContainSingle().Subject;
        step.Expect.Expected.Should().BeNull();
        step.ExpectedParameter.Should().Be("text_1").And.Be(step.TextParameter);
        File.ReadAllText(ProfileFile).Should().NotContain(Secret);
        JsonSerializer.Serialize(_harness.Memory.Snapshot(Environment.ProcessId)).Should().NotContain(Secret);
        JsonSerializer.Serialize(_harness.Memory.GetVerifiedSteps(Environment.ProcessId)).Should().NotContain(Secret);
    }

    [Fact]
    public async Task A_step_quoting_a_typed_text_is_left_out_and_reported()
    {
        // Contains its own text, then an earlier one, then equals an earlier one.
        await TypeSecret(new SceneExpectation("value", "> " + Secret), shown: "> " + Secret);
        await Activate("Hello " + Secret);
        await Activate(Secret);
        await Activate("Done");

        JsonElement saved = Save();

        JsonElement[] skipped = saved.GetProperty("data").GetProperty("skippedSteps").EnumerateArray().ToArray();
        skipped.Select(s => s.GetProperty("index").GetInt32()).Should().Equal(0, 1, 2);
        skipped.Should().OnlyContain(s => s.GetProperty("reason").GetString() == "expected_contains_typed_text");
        _profiles.Load(ProfileName).Steps.Should().ContainSingle().Which.Expect.Expected.Should().Be("Done");
        File.ReadAllText(ProfileFile).Should().NotContain(Secret);
    }

    [Theory]
    [InlineData("value_contains", Secret, "hunter2")]
    [InlineData("value", Secret + " ", Secret)]
    public async Task A_step_expecting_a_part_of_a_typed_text_is_left_out(string kind, string typed, string expected)
    {
        _harness.Driver.Pinned = _ => TruthDriver.State(value: expected);
        JsonElement result = await _harness.Act(new SceneExpectation(kind, expected), "set_value", typed);
        TruthHarness.Status(result).Should().Be("verified", result.ToString());
        await Activate("Done");

        JsonElement saved = Save();

        saved.GetProperty("data").GetProperty("skippedSteps")[0].GetProperty("reason").GetString()
            .Should().Be("expected_contains_typed_text");
        _profiles.Load(ProfileName).Steps.Should().ContainSingle();
        File.ReadAllText(ProfileFile).Should().NotContain("hunter2");
    }

    [Fact]
    public async Task A_renamed_button_is_saved_in_a_form_that_runs_again()
    {
        const string before = "Connect";
        const string after = "Disconnect";
        _harness.Driver.Elements[0] = TruthDriver.Element("e1", "Button", before);
        _harness.Driver.Pinned = _ => TruthDriver.State(name: after);
        await Activate(after);
        Save();

        JsonElement ran = await Run(parameters: null);

        ran.GetProperty("status").GetString().Should().Be("verified", ran.ToString());
        _profiles.Load(ProfileName).Steps[0].Expect.Locator.Should().BeNull();
    }

    [Theory]
    [InlineData("name_contains", "Conn")]
    [InlineData("name", "Disconnect")]
    public void A_locator_is_not_made_of_a_name_the_action_may_change(string kind, string expected)
    {
        ProfileStep step = new(new ElementLocator(Name: "Connect"), "activate", new SceneExpectation(kind, expected));

        GuardrailScope.Parse(ApplicationProfileTool.Save(
            _profiles, new SessionTarget(), ProfileName, [step], Environment.ProcessId));

        _profiles.Load(ProfileName).Steps[0].Expect.Locator.Should().BeNull();
    }

    [Fact]
    public void A_saved_expectation_reads_in_the_window_of_its_step()
    {
        ProfileStep step = new(new ElementLocator(AutomationId: "txtName"), "set_value", new SceneExpectation("value"),
            TextParameter: "text_1", WindowTitle: "Options", ExpectedParameter: "text_1");

        GuardrailScope.Parse(ApplicationProfileTool.Save(
            _profiles, new SessionTarget(), ProfileName, [step], Environment.ProcessId));

        _profiles.Load(ProfileName).Steps[0].Expect.WindowTitle.Should().Be("Options");
    }

    [Fact]
    public async Task A_recorded_expectation_keeps_the_window_of_its_observation()
    {
        _harness.Driver.Pinned = _ => TruthDriver.State(value: "typed");
        SceneStore.Entry entry = VerifiedSceneTool.Capture(_harness.Store, Environment.ProcessId, TruthDriver.MainTitle);

        await _harness.Act(new SceneExpectation("value", "typed"), entry: entry);

        _harness.Memory.GetVerifiedSteps(Environment.ProcessId).Should().ContainSingle()
            .Which.Expect.WindowTitle.Should().Be(TruthDriver.MainTitle);
    }

    [Fact]
    public async Task An_element_named_after_a_typed_text_is_left_out()
    {
        await TypeSecret(new SceneExpectation("value", Secret), shown: Secret);
        _harness.Driver.Elements[0] = TruthDriver.Element("e1", "ListItem", Secret);
        await Activate("Done");

        Save();

        File.ReadAllText(ProfileFile).Should().NotContain(Secret);
    }

    [Fact]
    public async Task A_run_needs_the_parameter_first_and_checks_the_supplied_text()
    {
        await TypeSecret(new SceneExpectation("value", Secret), shown: Secret);
        Save();

        JsonElement missing = await Run(parameters: null);
        missing.GetProperty("error").GetString().Should().Contain("text_1");
        _harness.Driver.Acts.Should().Be(1);

        _harness.Driver.Pinned = _ => TruthDriver.State(value: "other");
        // The stored expectation names its element, which the stand-in reader cannot see.
        _harness.Driver.Elements[0] = _harness.Driver.Elements[0] with { Actions = ["set_value"] };
        JsonElement ran = await Run(new Dictionary<string, string> { ["text_1"] = "other" });

        _harness.Driver.Actions[^1].Text.Should().Be("other");
        _harness.Driver.Actions[^1].Expect.Expected.Should().Be("other", ran.ToString());
        _profiles.Load(ProfileName).Steps[0].Expect.Expected.Should().BeNull();
    }

    [Fact]
    public void A_saved_step_may_take_its_expected_text_from_a_parameter()
    {
        ProfileStep step = new(new ElementLocator(Name: "Save"), "set_value", new SceneExpectation("value"),
            TextParameter: "text_1", ExpectedParameter: "text_1");

        JsonElement saved = GuardrailScope.Parse(ApplicationProfileTool.Save(
            _profiles, new SessionTarget(), ProfileName, [step], Environment.ProcessId));

        saved.GetProperty("success").GetBoolean().Should().BeTrue(saved.ToString());
        _profiles.Load(ProfileName).Steps[0].Expect.Locator.Should().Be(step.Target);
    }

    [Fact]
    public async Task A_profile_file_of_version_0_8_3_loads_and_runs()
    {
        (string path, string version, string hash) = ApplicationProfiles.Fingerprint(Environment.ProcessId);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(ProfileFile, Version083Profile
            .Replace("@executable", JsonSerializer.Serialize(path), StringComparison.Ordinal)
            .Replace("@version", JsonSerializer.Serialize(version), StringComparison.Ordinal)
            .Replace("@hash", hash, StringComparison.Ordinal));

        JsonElement ran = await Run(new Dictionary<string, string> { ["text_1"] = Secret });

        ran.GetProperty("status").GetString().Should().Be("verified", ran.ToString());
        _harness.Driver.Actions.Should().ContainSingle().Which.Text.Should().Be(Secret);
    }

    // As save_app_profile wrote it: indented, camelCase, nulls included, no expectedParameter.
    private const string Version083Profile = """
        {
          "name": "typed",
          "executable": @executable,
          "version": @version,
          "sha256": "@hash",
          "steps": [
            {
              "target": { "automationId": null, "name": "Save", "className": null, "controlType": "Button", "nameContains": null, "index": null, "descendantText": null },
              "action": "set_value",
              "expect": { "kind": "exists", "expected": null, "locator": { "name": "Save" }, "windowTitle": null, "typeName": null, "fieldName": null, "cssSelector": null },
              "textParameter": "text_1",
              "itemName": null,
              "windowTitle": null
            }
          ],
          "schemaVersion": 1
        }
        """;

    private string ProfileFile => Path.Combine(_directory, ProfileName + ".json");

    private async Task TypeSecret(SceneExpectation expect, string shown)
    {
        _harness.Driver.Pinned = _ => TruthDriver.State(value: shown);
        JsonElement result = await _harness.Act(expect, "set_value", Secret);
        TruthHarness.Status(result).Should().Be("verified", result.ToString());
    }

    private async Task Activate(string name)
    {
        _harness.Driver.Pinned = _ => TruthDriver.State(name: name);
        JsonElement result = await _harness.Act(new SceneExpectation("name", name));
        TruthHarness.Status(result).Should().Be("verified", result.ToString());
    }

    private JsonElement Save() => GuardrailScope.Parse(ApplicationProfileTool.SaveVerifiedHistory(
        _profiles, new SessionTarget(), _harness.Memory, ProfileName, Environment.ProcessId));

    private async Task<JsonElement> Run(Dictionary<string, string>? parameters) => GuardrailScope.Parse(
        await ApplicationProfileTool.Run(
            _profiles, _harness.Store, new SessionTarget(), ProfileName, parameters, Environment.ProcessId, dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken));
}
