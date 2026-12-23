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

/// <summary>A batch or profile answer is never lost to a capture or a search that fails.</summary>
public sealed class RecoveryCaptureTests : IDisposable
{
    private const string Batch = "run_verified_steps";
    private const string Profile = "run_app_profile";
    private const string ProfileName = "recovery";

    private static readonly SceneExpectation Holds = new("window_open", WindowTitle: WindowedDriver.MainTitle);
    private static readonly SceneExpectation Fails = new("window_open", WindowTitle: "Missing");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
    private readonly WindowedHarness _harness = new();

    public RecoveryCaptureTests() => _harness.Driver.Add(2);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(Batch)]
    [InlineData(Profile)]
    public async Task A_refused_step_keeps_its_answer_when_the_recovery_capture_fails(string tool)
    {
        _harness.Driver.BeforeCapture = () => throw new InvalidOperationException("gone");

        JsonElement result = await Run(tool, (1, Holds), (7, Holds));

        TruthHarness.Status(result).Should().Be("blocked", result.ToString());
        result.GetProperty("results").GetArrayLength().Should().Be(1);
        result.GetProperty("completed").GetInt32().Should().Be(1);
        HasObject(result, "recovery").Should().BeFalse();
    }

    [Theory]
    [InlineData(Batch)]
    [InlineData(Profile)]
    public async Task A_stopped_step_keeps_its_answer_when_the_recovery_capture_fails(string tool)
    {
        _harness.Driver.BeforeCapture = () => throw new ArgumentException("gone");

        JsonElement result = await Run(tool, (1, Fails));

        TruthHarness.Status(result).Should().Be("stopped", result.ToString());
        result.GetProperty("results").GetArrayLength().Should().Be(1);
    }

    [Theory]
    [InlineData(Batch)]
    [InlineData(Profile)]
    public async Task A_stopped_answer_carries_a_recovery_capture(string tool)
    {
        JsonElement result = await Run(tool, (1, Fails));

        TruthHarness.Status(result).Should().Be("stopped", result.ToString());
        HasObject(result, "recovery").Should().BeTrue(result.ToString());
    }

    [Fact]
    public async Task A_finished_batch_keeps_its_answer_when_the_next_observation_fails()
    {
        _harness.Driver.BeforeCapture = () => throw new System.ComponentModel.Win32Exception(5);

        JsonElement result = await Run(Batch, (1, Holds));

        TruthHarness.Status(result).Should().Be("verified", result.ToString());
        result.GetProperty("results").GetArrayLength().Should().Be(1);
    }

    [Theory]
    [InlineData(Batch)]
    [InlineData(Profile)]
    public async Task A_search_that_fails_because_the_process_ended_answers_exited(string tool)
    {
        _harness.Driver.BeforeSearch = () =>
        {
            if (_harness.Driver.Acts == 0) return;
            _harness.EndProcess();
            throw new InvalidOperationException("Process has exited.");
        };

        JsonElement result = await Run(tool, (1, Holds), (2, Holds));

        TruthHarness.Status(result).Should().Be("blocked", result.ToString());
        result.GetProperty("message").GetString().Should().Contain("process exited");
        result.GetProperty("completed").GetInt32().Should().Be(1);
        result.GetProperty("results").GetArrayLength().Should().Be(1);
    }

    [Theory]
    [InlineData(Batch)]
    [InlineData(Profile)]
    public async Task A_search_that_fails_in_a_running_process_keeps_its_error(string tool)
    {
        _harness.Driver.BeforeSearch = () => throw new InvalidOperationException("provider failure");

        JsonElement result = await Run(tool, (1, Holds));

        result.GetProperty("error").GetString().Should().Contain("provider failure");
    }

    [Theory]
    [InlineData(Batch)]
    [InlineData(Profile)]
    public async Task A_refused_step_leaves_no_search_scene_as_the_latest(string tool)
    {
        _harness.Driver.BeforeCapture = () => throw new InvalidOperationException("no page");
        _harness.Store.Add(Environment.ProcessId, 0, null, new SceneCapture([], [], false, "uia"));

        await Run(tool, (7, Holds));

        _harness.Store.Latest().Should().BeNull();
    }

    private static bool HasObject(JsonElement result, string property) =>
        result.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Object;

    // Each step targets the button of that number; 7 does not exist.
    private async Task<JsonElement> Run(string tool, params (int Button, SceneExpectation Expect)[] steps)
    {
        ElementLocator[] targets = steps.Select(s => new ElementLocator(Name: "Button " + s.Button)).ToArray();
        if (tool == Batch)
        {
            return GuardrailScope.Parse(await VerifiedBatchTool.RunVerifiedSteps(
                _harness.Store, new SessionTarget(),
                steps.Select((s, i) => new VerifiedBatchStep(targets[i], "activate", s.Expect, TimeoutMs: 1)).ToArray(),
                Environment.ProcessId, cancellationToken: TestContext.Current.CancellationToken));
        }

        ApplicationProfiles profiles = new(_directory);
        (string path, string version, string hash) = ApplicationProfiles.Fingerprint(Environment.ProcessId);
        profiles.Save(new ApplicationProfile(
            ProfileName, path, version, hash,
            steps.Select((s, i) => new ProfileStep(targets[i], "activate", s.Expect)).ToArray()));
        return GuardrailScope.Parse(await ApplicationProfileTool.Run(
            profiles, _harness.Store, new SessionTarget(), ProfileName, processId: Environment.ProcessId, dryRun: false,
            cancellationToken: TestContext.Current.CancellationToken));
    }
}
