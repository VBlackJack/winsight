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

/// <summary>What a profile run supplies is not written to a later profile.</summary>
public sealed class ProfileRunPrivacyTests : IDisposable
{
    private const string Owner = "Jane Roe 1985-04-12";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
    private readonly TruthHarness _harness = new();
    // The stop switch of the person must not decide these tests.
    private readonly GuardrailScope _scope = new();

    public void Dispose()
    {
        _scope.Dispose();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_supplied_expected_value_is_not_saved_from_the_history()
    {
        ApplicationProfiles profiles = new(_directory);
        ProfileStep step = new(
            new ElementLocator(Name: "Save"), "activate",
            new SceneExpectation("name"), ExpectedParameter: "owner");
        Store(profiles, "source", step);
        _harness.Driver.Pinned = _ => TruthDriver.State(name: Owner);

        JsonElement ran = GuardrailScope.Parse(await ApplicationProfileTool.Run(
            profiles, _harness.Store, new SessionTarget(), "source", new Dictionary<string, string> { ["owner"] = Owner },
            Environment.ProcessId, dryRun: false, cancellationToken: TestContext.Current.CancellationToken));
        TruthHarness.Status(ran).Should().Be("verified", ran.ToString());
        ApplicationProfileTool.SaveVerifiedHistory(
            profiles, new SessionTarget(), _harness.Memory, "copy", Environment.ProcessId);

        foreach (string file in Directory.GetFiles(_directory))
        {
            File.ReadAllText(file).Should().NotContain(Owner);
        }
        _harness.Memory.GetSkippedSteps(Environment.ProcessId).Should().ContainSingle();
    }

    [Fact]
    public async Task A_supplied_state_is_not_remembered_as_a_text()
    {
        ApplicationProfiles profiles = new(_directory);
        ProfileStep step = new(
            new ElementLocator(Name: "Save"), "activate",
            new SceneExpectation("visible"), ExpectedParameter: "shown");
        Store(profiles, "state", step);
        _harness.Driver.Pinned = _ => TruthDriver.State();

        await ApplicationProfileTool.Run(
            profiles, _harness.Store, new SessionTarget(), "state", new Dictionary<string, string> { ["shown"] = "true" },
            Environment.ProcessId, dryRun: false, cancellationToken: TestContext.Current.CancellationToken);

        _harness.Memory.GetTypedTexts(Environment.ProcessId).Should().BeEmpty();
    }

    // Written as is: saving through the tool would add a locator, which only the real reader can follow.
    private static void Store(ApplicationProfiles profiles, string name, ProfileStep step)
    {
        (string path, string version, string hash) = ApplicationProfiles.Fingerprint(Environment.ProcessId);
        profiles.Save(new ApplicationProfile(name, path, version, hash, [step]));
    }
}
