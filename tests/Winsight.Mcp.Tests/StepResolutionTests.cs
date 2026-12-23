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

/// <summary>Batch and profile steps find their target in scenes larger than one page.</summary>
public sealed class StepResolutionTests
{
    private const int SceneSize = 500;
    private const int PageSize = 200;
    private const int FarPosition = 450;
    private const string BatchTool = "run_verified_steps";
    private const string ProfileTool = "run_app_profile";
    private const string TargetName = "Target";

    private static readonly SceneExpectation Holds = new("absent", Locator: new ElementLocator(Name: "Gone"));

    [Theory]
    [InlineData(BatchTool)]
    [InlineData(ProfileTool)]
    public async Task A_target_beyond_the_first_page_is_acted_on(string tool)
    {
        TruthHarness harness = Large(FarPosition);

        JsonElement result = await Run(tool, harness, Holds);

        result.GetProperty("status").GetString().Should().Be("verified", result.ToString());
        harness.Driver.Acts.Should().Be(1);
    }

    [Theory]
    [InlineData(BatchTool, false, "step_target_ambiguous", 2)]
    [InlineData(ProfileTool, false, "step_target_ambiguous", 2)]
    [InlineData(BatchTool, true, "step_target_ambiguous", 2)]
    [InlineData(ProfileTool, true, "step_target_ambiguous", 2)]
    [InlineData(BatchTool, true, "scene_incomplete", 1)]
    [InlineData(ProfileTool, true, "scene_incomplete", 1)]
    [InlineData(BatchTool, false, "step_target_not_found", 0)]
    [InlineData(ProfileTool, false, "step_target_not_found", 0)]
    public async Task A_refused_step_says_why(string tool, bool walkCut, string code, int targets)
    {
        TruthHarness harness = Large(Enumerable.Range(0, targets).Select(i => FarPosition - i).ToArray());
        harness.Driver.WalkCut = walkCut;

        JsonElement result = await Run(tool, harness, Holds);

        result.GetProperty("status").GetString().Should().Be("blocked", result.ToString());
        GuardrailScope.Code(result).Should().Be(code);
        result.GetProperty("data").TryGetProperty("truncationReason", out _).Should().Be(code == "scene_incomplete");
        result.GetProperty("recovery").GetProperty("capture").GetProperty("elements").GetArrayLength()
            .Should().BeLessThanOrEqualTo(PageSize);
        harness.Driver.Acts.Should().Be(0);
    }

    [Fact]
    public async Task Any_change_keeps_the_whole_page_as_its_baseline()
    {
        // A one-element baseline would read the rest of the scene as added.
        TruthHarness harness = Large(1);

        JsonElement result = await Run(BatchTool, harness, new SceneExpectation("any_change"));

        result.GetProperty("status").GetString().Should().Be("blocked", result.ToString());
        GuardrailScope.Code(result).Should().Be("scene_incomplete");
    }

    private static TruthHarness Large(params int[] targets)
    {
        TruthHarness harness = new();
        harness.Driver.Elements.Clear();
        for (int i = 0; i < SceneSize; i++)
        {
            harness.Driver.Elements.Add(TruthDriver.Element(
                "e" + (i + 1), "Button", targets.Contains(i) ? TargetName : "Item " + i));
        }
        return harness;
    }

    private static async Task<JsonElement> Run(string tool, TruthHarness harness, SceneExpectation expect)
    {
        ElementLocator locator = new(Name: TargetName);
        if (tool == BatchTool)
        {
            return GuardrailScope.Parse(await VerifiedBatchTool.RunVerifiedSteps(
                harness.Store, new SessionTarget(), [new VerifiedBatchStep(locator, "activate", expect, TimeoutMs: 1)],
                Environment.ProcessId, cancellationToken: TestContext.Current.CancellationToken));
        }

        string directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
        try
        {
            ApplicationProfiles profiles = new(directory);
            (string path, string version, string hash) = ApplicationProfiles.Fingerprint(Environment.ProcessId);
            profiles.Save(new ApplicationProfile("large", path, version, hash, [new ProfileStep(locator, "activate", expect)]));
            return GuardrailScope.Parse(await ApplicationProfileTool.Run(
                profiles, harness.Store, new SessionTarget(), "large", processId: Environment.ProcessId, dryRun: false,
                cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
