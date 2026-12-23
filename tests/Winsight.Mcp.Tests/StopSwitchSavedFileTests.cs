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

using System.Drawing;
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.UserActivity;
using Winsight.Core.Modules.VisualRegression;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>While the person has stopped Winsight, nothing already saved is replaced and nothing trusted later is written.</summary>
public sealed class StopSwitchSavedFileTests : IDisposable
{
    // The System process owns no window, so a capture that is attempted fails without reaching the desktop.
    private const int NoWindowProcessId = 4;
    private const string ProfileName = "stopped";

    private static readonly byte[] SavedBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
    private static readonly byte[] CandidateBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 2];

    private readonly GuardrailScope _scope = new();

    public StopSwitchSavedFileTests()
    {
        Directory.CreateDirectory(_scope.Directory);
        _scope.Set(CompareVisualBaselineTool.BaselineDirectoryVariable, _scope.Directory)
            .Set(ScreenshotOutput.OutputDirectoryVariable, _scope.Directory)
            .Set(ToolAccessPolicy.DryRunVariable, null);
    }

    public void Dispose() => _scope.Dispose();

    [Fact]
    public void A_stop_refuses_to_replace_a_baseline_and_leaves_its_bytes()
    {
        string baseline = WriteFile("baseline.png", SavedBytes);
        string candidate = WriteFile("candidate.png", CandidateBytes);
        _scope.Stop.Set();

        CallToolResult? refusal = CompareVisualBaselineTool.ReplaceBaseline(candidate, baseline);

        AssertStopRefusal(refusal);
        File.ReadAllBytes(baseline).Should().Equal(SavedBytes);
    }

    [Fact]
    public void A_stop_refuses_to_create_a_baseline_and_its_directory()
    {
        string candidate = WriteFile("candidate.png", CandidateBytes);
        string directory = Path.Combine(_scope.Directory, "new");
        _scope.Stop.Set();

        CallToolResult? refusal = CompareVisualBaselineTool.ReplaceBaseline(candidate, Path.Combine(directory, "b.png"));

        AssertStopRefusal(refusal);
        Directory.Exists(directory).Should().BeFalse();
    }

    [Fact]
    public void Without_a_stop_a_baseline_is_replaced()
    {
        string baseline = WriteFile("baseline.png", SavedBytes);
        string candidate = WriteFile("candidate.png", CandidateBytes);

        CallToolResult? refusal = CompareVisualBaselineTool.ReplaceBaseline(candidate, baseline);

        refusal.Should().BeNull();
        File.ReadAllBytes(baseline).Should().Equal(CandidateBytes);
    }

    [Fact]
    public void A_stop_does_not_refuse_a_comparison_before_its_capture()
    {
        WriteFile("baseline.png", SavedBytes);
        _scope.Stop.Set();

        CallToolResult result = Compare(updateBaseline: false);

        ErrorOf(result).Should().Contain($"process {NoWindowProcessId}");
    }

    [Fact]
    public void A_stop_does_not_refuse_the_dry_run_of_a_baseline_update()
    {
        _scope.Set(ToolAccessPolicy.DryRunVariable, "1");
        _scope.Stop.Set();

        CallToolResult result = Compare(updateBaseline: true);

        JsonElement json = Json(result);
        json.GetProperty("success").GetBoolean().Should().BeTrue(json.ToString());
        json.GetProperty("data").GetProperty("dryRun").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void A_stop_refuses_to_capture_over_an_existing_file_and_leaves_its_bytes()
    {
        string existing = WriteFile("existing.png", SavedBytes);
        _scope.Stop.Set();

        CallToolResult result = Capture(existing);

        AssertStopRefusal(result);
        File.ReadAllBytes(existing).Should().Equal(SavedBytes);
    }

    [Fact]
    public void A_stop_does_not_refuse_a_capture_to_a_new_path()
    {
        _scope.Set(CompareVisualBaselineTool.BaselineDirectoryVariable, Path.Combine(_scope.Directory, "baselines"));
        _scope.Stop.Set();

        CallToolResult result = Capture(Path.Combine(_scope.Directory, "new.png"));

        ErrorOf(result).Should().Contain($"process {NoWindowProcessId}");
    }

    [Fact]
    public void A_stop_refuses_a_capture_to_a_new_path_under_the_baseline_directory()
    {
        string baselines = Path.Combine(_scope.Directory, "baselines");
        _scope.Set(CompareVisualBaselineTool.BaselineDirectoryVariable, baselines);
        _scope.Stop.Set();

        CallToolResult result = Capture(Path.Combine(_scope.Directory, "BASELINES", "new.png"));

        AssertStopRefusal(result);
    }

    [Fact]
    public void A_stop_does_not_refuse_a_capture_beside_the_baseline_directory_under_the_same_prefix()
    {
        _scope.Set(CompareVisualBaselineTool.BaselineDirectoryVariable, Path.Combine(_scope.Directory, "baselines"));
        _scope.Stop.Set();

        CallToolResult result = Capture(Path.Combine(_scope.Directory, "baselines-other", "new.png"));

        ErrorOf(result).Should().Contain($"process {NoWindowProcessId}");
    }

    [Fact]
    public void Without_a_stop_a_capture_over_an_existing_file_is_attempted()
    {
        CallToolResult result = Capture(WriteFile("existing.png", SavedBytes));

        ErrorOf(result).Should().Contain($"process {NoWindowProcessId}");
    }

    [Fact]
    public void A_stop_during_a_capture_leaves_the_existing_file()
    {
        string existing = WriteFile("existing.png", SavedBytes);

        CallToolResult result = CaptureStoppedWhilePrinting(existing);

        AssertStopRefusal(result);
        File.ReadAllBytes(existing).Should().Equal(SavedBytes);
    }

    [Fact]
    public void A_stop_during_a_capture_writes_no_new_baseline()
    {
        string baselines = Path.Combine(_scope.Directory, "baselines");
        _scope.Set(CompareVisualBaselineTool.BaselineDirectoryVariable, baselines);
        string path = Path.Combine(baselines, "new.png");

        CallToolResult result = CaptureStoppedWhilePrinting(path);

        AssertStopRefusal(result);
        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public void While_stopped_no_old_capture_is_deleted()
    {
        const int MoreThanRetained = 51;
        for (int i = 0; i < MoreThanRetained; i++)
        {
            WriteFile($"screenshot-{i}.png", SavedBytes);
        }
        _scope.Stop.Set();

        ScreenshotOutput.BuildTimestampedPath("screenshot-");

        Directory.GetFiles(_scope.Directory, "screenshot-*.png").Should().HaveCount(MoreThanRetained);
    }

    // The person stops Winsight while the window is printing.
    private CallToolResult CaptureStoppedWhilePrinting(string outputPath) => CaptureScreenshotTool.CaptureScreenshot(
        new WindowCapture(
            (_, _) => true,
            (Graphics _, IntPtr _, out int win32Error) =>
            {
                _scope.Stop.Set();
                win32Error = 0;
                return true;
            },
            _ => new WindowBounds(0, 0, 64, 48),
            (_, _) => new IntPtr(1)),
        new SessionTarget(), outputPath, includeImage: false, processId: Environment.ProcessId);

    [Fact]
    public void A_stop_refuses_to_replace_a_saved_profile_and_leaves_its_bytes()
    {
        SaveProfile("First").GetProperty("success").GetBoolean().Should().BeTrue();
        string file = Directory.GetFiles(ProfileDirectory, "*.json").Single();
        byte[] saved = File.ReadAllBytes(file);
        _scope.Stop.Set();

        JsonElement refused = SaveProfile("Second");

        AssertStopRefusal(refused);
        File.ReadAllBytes(file).Should().Equal(saved);
    }

    [Fact]
    public void A_stop_does_not_refuse_the_dry_run_of_a_profile_save()
    {
        _scope.Stop.Set();

        JsonElement result = SaveProfile("First", dryRun: true);

        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        Directory.Exists(ProfileDirectory).Should().BeFalse();
    }

    [Fact]
    public async Task A_stop_refuses_to_save_the_verified_history_as_a_profile()
    {
        TruthHarness harness = new();
        harness.Driver.Pinned = _ => TruthDriver.State(name: "Saved");
        JsonElement acted = await harness.Act(new SceneExpectation("name", "Saved"));
        TruthHarness.Status(acted).Should().Be("verified", acted.ToString());
        _scope.Stop.Set();

        JsonElement refused = GuardrailScope.Parse(ApplicationProfileTool.SaveVerifiedHistory(
            new ApplicationProfiles(ProfileDirectory), new SessionTarget(), harness.Memory, ProfileName,
            Environment.ProcessId));

        AssertStopRefusal(refused);
        Directory.Exists(ProfileDirectory).Should().BeFalse();
    }

    private string ProfileDirectory => Path.Combine(_scope.Directory, "profiles");

    private string WriteFile(string name, byte[] bytes)
    {
        string path = Path.Combine(_scope.Directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static CallToolResult Compare(bool updateBaseline) => CompareVisualBaselineTool.CompareVisualBaseline(
        new WindowCapture(), new VisualDiffer(), new SessionTarget(), "baseline.png",
        updateBaseline: updateBaseline, processId: NoWindowProcessId);

    private static CallToolResult Capture(string outputPath) => CaptureScreenshotTool.CaptureScreenshot(
        new WindowCapture(), new SessionTarget(), outputPath, processId: NoWindowProcessId);

    private JsonElement SaveProfile(string element, bool dryRun = false)
    {
        ProfileStep step = new(
            new ElementLocator(Name: element), "activate",
            new SceneExpectation("exists", Locator: new ElementLocator(Name: element)));
        return GuardrailScope.Parse(ApplicationProfileTool.Save(
            new ApplicationProfiles(ProfileDirectory), new SessionTarget(), ProfileName, [step],
            Environment.ProcessId, dryRun));
    }

    private static JsonElement Json(CallToolResult result) =>
        GuardrailScope.Parse(result.Content.OfType<TextContentBlock>().First().Text);

    private static string? ErrorOf(CallToolResult result) => Json(result).GetProperty("error").GetString();

    private static void AssertStopRefusal(CallToolResult? result)
    {
        result.Should().NotBeNull();
        result!.IsError.Should().BeTrue();
        AssertStopRefusal(Json(result));
    }

    private static void AssertStopRefusal(JsonElement result)
    {
        result.GetProperty("success").GetBoolean().Should().BeFalse(result.ToString());
        GuardrailScope.Code(result).Should().Be(UserActivityPolicy.StoppedByUserCode, result.ToString());
        result.GetProperty("data").GetProperty("retryable").GetBoolean().Should().BeFalse();
    }
}
