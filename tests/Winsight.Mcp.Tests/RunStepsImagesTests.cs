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

using System.Runtime.Versioning;
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

[SupportedOSPlatform("windows")]
public sealed class RunStepsImagesTests : IDisposable
{
    private const int SystemProcessId = 4;
    private const string Journal = """{"success":true}""";
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));

    public RunStepsImagesTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void One_screenshot_gives_one_image_after_the_unchanged_journal()
    {
        CallToolResult result = BatchImages.ToResult(Journal, Batch(Shot(0)), includeImages: true);

        result.IsError.Should().NotBe(true);
        result.Content.Should().HaveCount(3);
        Text(result, 0).Should().Be(Journal);
        Text(result, 1).Should().Be("""{"inlineImageSteps":[0]}""");
        ImageContentBlock image = result.Content[2].Should().BeOfType<ImageContentBlock>().Subject;
        image.MimeType.Should().Be("image/png");
        image.DecodedData.ToArray().Should().Equal(Png(0));
    }

    [Fact]
    public void Six_screenshots_give_the_last_four_in_step_order()
    {
        StepResult[] shots = [Shot(0), Shot(1), Shot(2), Shot(3), Shot(4), Shot(5)];

        CallToolResult result = BatchImages.ToResult(Journal, Batch(shots), includeImages: true);

        Text(result, 1).Should().Be("""{"inlineImageSteps":[2,3,4,5],"imagesOmitted":2}""");
        result.Content.OfType<ImageContentBlock>().Select(image => image.DecodedData.ToArray()[^1])
            .Should().Equal((byte)2, (byte)3, (byte)4, (byte)5);
    }

    [Fact]
    public void A_missing_or_foreign_file_is_omitted_not_fatal()
    {
        string notPng = Path.Combine(_directory, "text.png");
        File.WriteAllText(notPng, "not a picture");

        CallToolResult result = BatchImages.ToResult(
            Journal,
            Batch(Shot(0), ShotAt(1, Path.Combine(_directory, "absent.png")), ShotAt(2, notPng), ShotAt(3, _directory)),
            includeImages: true);

        Text(result, 1).Should().Be("""{"inlineImageSteps":[0],"imagesOmitted":3}""");
        result.Content.OfType<ImageContentBlock>().Should().ContainSingle();
    }

    [Fact]
    public void A_file_written_twice_is_shown_for_the_later_step_only()
    {
        StepResult first = Shot(0);
        string path = ((ScreenshotResult)first.Data!).Path;

        CallToolResult result = BatchImages.ToResult(Journal, Batch(first, ShotAt(1, path)), includeImages: true);

        Text(result, 1).Should().Be("""{"inlineImageSteps":[1],"imagesOmitted":1}""");
    }

    [Fact]
    public void Two_spellings_of_one_file_are_the_same_file()
    {
        StepResult first = Shot(0);
        string path = ((ScreenshotResult)first.Data!).Path;

        CallToolResult result = BatchImages.ToResult(
            Journal, Batch(first, ShotAt(1, path.Replace('\\', '/'))), includeImages: true);

        Text(result, 1).Should().Be("""{"inlineImageSteps":[1],"imagesOmitted":1}""");
    }

    [Fact]
    public void The_tool_returns_the_images_of_the_batch_it_ran()
    {
        ScriptedWaits waits = ShootingWaits();

        CallToolResult result = RunTool(waits, includeImages: true, Wait);
        string journal = RunStepsTool.RunSteps(
            waits.Runner(), new DiagnosticsObserver(), new SessionTarget(), [Wait],
            cancellationToken: TestContext.Current.CancellationToken);

        result.Content.Should().HaveCount(3);
        Text(result, 0).Should().Be(journal);
        Text(result, 1).Should().Be("""{"inlineImageSteps":[0]}""");
        result.Content[2].Should().BeOfType<ImageContentBlock>();
    }

    [Fact]
    public void The_tool_returns_no_image_when_told_not_to()
    {
        CallToolResult result = RunTool(ShootingWaits(), includeImages: false, Wait);

        result.Content.Should().ContainSingle();
    }

    [Fact]
    public void The_tool_returns_the_shots_of_a_batch_that_failed()
    {
        ScriptedWaits waits = ShootingWaits();
        Func<int, CancellationToken, OperationResult> shoot = waits.Script;
        waits.Script = (call, token) => call == 1 ? shoot(call, token) : OperationResult.Failure("no");

        CallToolResult result = RunTool(waits, includeImages: true, Wait, Wait);

        Text(result, 0).Should().Contain("\"success\":false");
        result.Content.OfType<ImageContentBlock>().Should().ContainSingle();
    }

    [Fact]
    public void A_failed_batch_still_returns_its_screenshots()
    {
        BatchResult failed = Batch(Shot(0), new StepResult(1, "assert", null, false, "no", null)) with
        {
            Success = false,
            FailedAtIndex = 1,
        };

        CallToolResult result = BatchImages.ToResult(Journal, failed, includeImages: true);

        result.IsError.Should().NotBe(true);
        result.Content.OfType<ImageContentBlock>().Should().ContainSingle();
    }

    [Fact]
    public void Only_the_journal_is_returned_without_images_to_show()
    {
        BatchImages.ToResult(Journal, Batch(Shot(0)), includeImages: false).Content.Should().ContainSingle();
        BatchImages.ToResult(Journal, Batch(Shot(0)) with { DryRun = true }, includeImages: true)
            .Content.Should().ContainSingle();
        BatchImages.ToResult(Journal, Batch(new StepResult(0, "screenshot", null, false, "no", null)), includeImages: true)
            .Content.Should().ContainSingle();
        BatchImages.ToResult(Journal, batch: null, includeImages: true).Content.Should().ContainSingle();
    }

    [Fact]
    public void A_dry_run_returns_the_text_of_the_string_tool_alone()
    {
        BatchStep[] steps = [new("click", AutomationId: "X", ProcessId: Environment.ProcessId)];
        CancellationToken token = TestContext.Current.CancellationToken;

        CallToolResult result = RunStepsTool.RunStepsWithImages(
            new ScriptedWaits().Runner(), new DiagnosticsObserver(), new SessionTarget(), steps, dryRun: true,
            cancellationToken: token);
        string journal = RunStepsTool.RunSteps(
            new ScriptedWaits().Runner(), new DiagnosticsObserver(), new SessionTarget(), steps, dryRun: true,
            cancellationToken: token);

        result.Content.Should().ContainSingle();
        Text(result, 0).Should().Be(journal);
    }

    [Fact]
    public void A_cancelled_call_throws_and_keeps_the_interrupted_journal()
    {
        using CancellationTokenSource cancel = new();
        ScriptedWaits waits = new()
        {
            Script = (_, token) =>
            {
                cancel.Cancel();
                token.ThrowIfCancellationRequested();
                return OperationResult.Ok();
            },
        };
        SessionMemory memory = new();
        BatchStep wait = new("wait", ProcessId: SystemProcessId, AutomationId: "X", Condition: "exists");

        Action run = () => RunStepsTool.RunStepsWithImages(
            waits.Runner(), new DiagnosticsObserver(), new SessionTarget(), [wait, wait], memory: memory,
            cancellationToken: cancel.Token);

        run.Should().Throw<OperationCanceledException>();
        memory.Snapshot(null).LastBatch!.ToolName.Should().Be("run_steps");
        waits.Calls.Should().Be(1);
    }

    [Fact]
    public async Task The_published_schema_gains_include_images_and_the_description_says_images()
    {
        await using InMemoryServer server = await InMemoryServer.StartAsync();

        IList<McpClientTool> tools = await server.Client.ListToolsAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        McpClientTool run = tools.Single(t => t.Name == "run_steps");
        JsonElement properties = run.ProtocolTool.InputSchema.GetProperty("properties");

        properties.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(
            "steps", "processId", "stopOnError", "captureExceptions", "maxDurationMs", "dryRun", "traceRun",
            "stopOnForegroundChange", "includeImages");
        properties.GetProperty("includeImages").GetProperty("default").GetBoolean().Should().BeTrue();
        run.Description.Should().Contain("come back as images").And.Contain($"last {BatchImages.MaxInlineImages}");
        tools.Single(t => t.Name == "replay_steps").ProtocolTool.InputSchema.GetProperty("properties")
            .TryGetProperty("includeImages", out _).Should().BeFalse();
    }

    private static BatchStep Wait => new("wait", ProcessId: SystemProcessId, AutomationId: "X", Condition: "exists");

    // A real screenshot needs a window: a wait step stands in by returning the same data.
    private ScriptedWaits ShootingWaits()
    {
        ScreenshotResult shot = (ScreenshotResult)Shot(0).Data!;
        return new ScriptedWaits { Script = (_, _) => OperationResult.OkWith(shot) };
    }

    private static CallToolResult RunTool(ScriptedWaits waits, bool includeImages, params BatchStep[] steps) =>
        RunStepsTool.RunStepsWithImages(
            waits.Runner(), new DiagnosticsObserver(), new SessionTarget(), steps, includeImages: includeImages,
            cancellationToken: TestContext.Current.CancellationToken);

    private static string Text(CallToolResult result, int index) =>
        result.Content[index].Should().BeOfType<TextContentBlock>().Subject.Text;

    private static byte[] Png(int marker) => [.. PngHeader, (byte)marker];

    private static BatchResult Batch(params StepResult[] steps) =>
        new(true, steps.Length, steps.Length, null, steps);

    private static StepResult ShotAt(int index, string path) =>
        new(index, "screenshot", null, true, null, new ScreenshotResult(path, 1, 1, DateTime.UtcNow));

    private StepResult Shot(int index)
    {
        string path = Path.Combine(_directory, $"shot-{index}.png");
        File.WriteAllBytes(path, Png(index));
        return ShotAt(index, path);
    }
}
