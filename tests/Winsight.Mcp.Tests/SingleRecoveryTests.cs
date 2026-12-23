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
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A stopped batch or profile answer holds one recovery observation, its own.</summary>
public sealed class SingleRecoveryTests : IDisposable
{
    private const string Batch = "run_verified_steps";
    private const string Profile = "run_app_profile";
    private const string ProfileName = "single-recovery";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
    private readonly TruthHarness _harness = new();

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(Batch)]
    [InlineData(Profile)]
    public async Task A_step_the_driver_refuses_carries_no_recovery_of_its_own(string tool)
    {
        _harness.Driver.OnAct = _ => OperationResult.Failure("stale: target identity, state, or geometry changed.");

        JsonElement result = await Run(tool);

        TruthHarness.Status(result).Should().Be("stopped", result.ToString());
        result.GetProperty("results")[0].TryGetProperty("recovery", out _).Should().BeFalse(result.ToString());
        result.GetProperty("recovery").ValueKind.Should().Be(JsonValueKind.Object);
    }

    // A window refused once raised is not read again for a recovery.
    [Theory]
    [InlineData(Batch, ToolAccessPolicy.PolicyDeniedCode)]
    [InlineData(Profile, ToolAccessPolicy.PolicyDeniedCode)]
    [InlineData(Batch, ToolAccessPolicy.FrameContentUnknownCode)]
    [InlineData(Profile, ToolAccessPolicy.FrameContentUnknownCode)]
    public async Task A_step_refused_for_what_the_window_shows_reads_it_no_further(string tool, string code)
    {
        _harness.Driver.OnAct = _ => OperationResult.FailureWith(code + ": refused.", new { code, retryable = false });

        JsonElement result = await Run(tool);

        TruthHarness.Status(result).Should().Be("stopped", result.ToString());
        result.GetProperty("results")[0].TryGetProperty("recovery", out _).Should().BeFalse(result.ToString());
        result.TryGetProperty("recovery", out _).Should().BeFalse(result.ToString());
    }

    private async Task<JsonElement> Run(string tool)
    {
        ElementLocator target = new(Name: "Save");
        SceneExpectation expect = new("window_open", WindowTitle: TruthDriver.MainTitle);
        if (tool == Batch)
        {
            return GuardrailScope.Parse(await VerifiedBatchTool.RunVerifiedSteps(
                _harness.Store, new SessionTarget(),
                [new VerifiedBatchStep(target, "activate", expect, TimeoutMs: 1)],
                Environment.ProcessId, cancellationToken: TestContext.Current.CancellationToken));
        }

        ApplicationProfiles profiles = new(_directory);
        (string path, string version, string hash) = ApplicationProfiles.Fingerprint(Environment.ProcessId);
        profiles.Save(new ApplicationProfile(
            ProfileName, path, version, hash, [new ProfileStep(target, "activate", expect)]));
        return GuardrailScope.Parse(await ApplicationProfileTool.Run(
            profiles, _harness.Store, new SessionTarget(), ProfileName, processId: Environment.ProcessId, dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken));
    }
}
