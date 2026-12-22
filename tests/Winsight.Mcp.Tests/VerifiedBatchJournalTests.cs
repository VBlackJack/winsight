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

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>The journal of the verified batch tools. The driver is a fake, so nothing is ever dispatched.</summary>
public sealed class VerifiedBatchJournalTests
{
    private const string ButtonName = "Button";
    private const string ProfileName = "journal-test";
    private const string ProfileTool = "run_app_profile";
    private const string BatchTool = "run_verified_steps";

    private sealed class FakeSceneDriver : ISceneDriver
    {
        public int Captures { get; private set; }

        public int Acts { get; private set; }

        public Action<int> OnAct { get; set; } = _ => { };

        public bool CaptureFails { get; set; }

        public SceneCapture Capture(int processId, string? title, int maximum, TimeSpan? timeBudget = null, TimeProvider? timeProvider = null)
        {
            Captures++;
            if (CaptureFails)
            {
                throw new InvalidOperationException("capture failed");
            }
            WindowBounds bounds = new(0, 0, 800, 600);
            SceneElement button = new(
                "e1", "uia", "Button", ButtonName, null, true, true, false, null, bounds, ["activate"],
                new WindowIdentity(processId, 42, bounds), new ElementLocator(Name: ButtonName), "id-e1");
            return new SceneCapture(
                [new WindowDescriptor(processId, 42, "App", "app", true, 0, 0, 800, 600)], [button], false, "uia");
        }

        public OperationResult Act(SceneElement node, SceneAction action, IReadOnlyList<SceneElement> additional, Action beforeDispatch)
        {
            beforeDispatch();
            OnAct(++Acts);
            return OperationResult.Ok();
        }
    }

    // Holds as soon as the step ran: the fake scene has no such element.
    private static readonly SceneExpectation Holds = new("absent", Locator: new ElementLocator(Name: "Gone"));

    private static readonly SceneExpectation NeverHolds =
        new("absent", Locator: new ElementLocator(Name: ButtonName));

    [Theory]
    [InlineData(BatchTool)]
    [InlineData(ProfileTool)]
    public async Task A_completed_batch_is_remembered(string tool)
    {
        (SceneStore store, _) = Arrange();

        await RunAsync(tool, store, [Holds, Holds], TestContext.Current.CancellationToken);

        LastBatch batch = Last(store);
        batch.ToolName.Should().Be(tool);
        batch.Outcome.Should().Be(BatchOutcome.Completed);
        batch.Completed.Should().Be(2);
        batch.Total.Should().Be(2);
        batch.ProcessId.Should().Be(Environment.ProcessId);
        batch.Steps.Should().Equal(
            new LastBatchStep(0, "activate", null, true, null), new LastBatchStep(1, "activate", null, true, null));
    }

    [Theory]
    [InlineData(BatchTool)]
    [InlineData(ProfileTool)]
    public async Task A_running_batch_shows_the_steps_done_and_the_one_in_progress(string tool)
    {
        (SceneStore store, FakeSceneDriver driver) = Arrange();
        LastBatch? during = null;
        driver.OnAct = act =>
        {
            if (act == 2)
            {
                during = Last(store);
            }
        };

        await RunAsync(tool, store, [Holds, Holds], TestContext.Current.CancellationToken);

        during!.Outcome.Should().Be(BatchOutcome.Running);
        during.FinishedAtUtc.Should().BeNull();
        during.Completed.Should().Be(1);
        during.Steps.Should().ContainSingle();
        during.CurrentIndex.Should().Be(1);
        Last(store).Steps.Should().HaveCount(2);
        Last(store).CurrentIndex.Should().BeNull();
    }

    [Theory]
    [InlineData(BatchTool)]
    [InlineData(ProfileTool)]
    public async Task An_unverified_step_is_remembered_with_its_status(string tool)
    {
        (SceneStore store, _) = Arrange();

        await RunAsync(tool, store, [NeverHolds, Holds], TestContext.Current.CancellationToken);

        LastBatch batch = Last(store);
        batch.Outcome.Should().Be(BatchOutcome.Failed);
        batch.FailedAtIndex.Should().Be(0);
        batch.Steps.Should().ContainSingle().Which.Code.Should().Be("dispatched_unconfirmed");
    }

    [Theory]
    [InlineData(BatchTool)]
    [InlineData(ProfileTool)]
    public async Task A_batch_cancelled_during_a_step_keeps_that_step_and_stops_observing(string tool)
    {
        (SceneStore store, FakeSceneDriver driver) = Arrange();
        using CancellationTokenSource cancel = new();
        int capturesAtCancel = 0;
        driver.OnAct = act =>
        {
            if (act == 2)
            {
                cancel.Cancel();
                capturesAtCancel = driver.Captures;
            }
        };

        Func<Task> run = () => RunAsync(tool, store, [Holds, Holds, Holds], cancel.Token);

        await run.Should().ThrowAsync<OperationCanceledException>();
        driver.Acts.Should().Be(2);
        driver.Captures.Should().Be(capturesAtCancel);
        LastBatch batch = Last(store);
        batch.Outcome.Should().Be(BatchOutcome.Cancelled);
        batch.InterruptedAtIndex.Should().Be(1);
        batch.Completed.Should().Be(1);
        batch.Steps.Should().HaveCount(2);
        batch.Steps[1].Should().Be(new LastBatchStep(1, "activate", null, false, "dispatched_unconfirmed"));
    }

    [Theory]
    [InlineData(BatchTool)]
    [InlineData(ProfileTool)]
    public async Task A_batch_that_throws_is_remembered_as_failed(string tool)
    {
        (SceneStore store, FakeSceneDriver driver) = Arrange();
        driver.CaptureFails = true;

        await RunAsync(tool, store, [Holds], TestContext.Current.CancellationToken);

        LastBatch batch = Last(store);
        batch.Outcome.Should().Be(BatchOutcome.Failed);
        batch.FailedAtIndex.Should().Be(0);
        batch.Steps.Should().BeEmpty();
    }

    [Theory]
    [InlineData(BatchTool)]
    [InlineData(ProfileTool)]
    public async Task A_step_without_a_target_is_remembered_as_blocked(string tool)
    {
        (SceneStore store, _) = Arrange();

        await RunAsync(tool, store, [Holds], TestContext.Current.CancellationToken, target: "Missing");

        LastBatch batch = Last(store);
        batch.Outcome.Should().Be(BatchOutcome.Failed);
        batch.FailedAtIndex.Should().Be(0);
        batch.Steps.Should().ContainSingle().Which.Code.Should().Be("blocked");
    }

    [Theory]
    [InlineData(BatchTool)]
    [InlineData(ProfileTool)]
    public async Task A_dry_run_is_not_remembered(string tool)
    {
        (SceneStore store, _) = Arrange();

        await RunAsync(tool, store, [Holds], TestContext.Current.CancellationToken, dryRun: true);

        store.Services.Memory.Snapshot(null).LastBatch.Should().BeNull();
    }

    [Fact]
    public void The_verified_tools_write_to_the_same_session_memory_as_the_others()
    {
        ServiceCollection services = new();
        Program.RegisterServices(services);
        using ServiceProvider provider = services.BuildServiceProvider();

        provider.GetRequiredService<SceneServices>().Memory
            .Should().BeSameAs(provider.GetRequiredService<SessionMemory>());
    }

    private static LastBatch Last(SceneStore store) => store.Services.Memory.Snapshot(null).LastBatch!;

    private static async Task RunAsync(
        string tool,
        SceneStore store,
        SceneExpectation[] expectations,
        CancellationToken token,
        string target = ButtonName,
        bool dryRun = false)
    {
        ElementLocator locator = new(Name: target);
        if (tool == BatchTool)
        {
            VerifiedBatchStep[] steps = expectations
                .Select(expect => new VerifiedBatchStep(locator, "activate", expect, TimeoutMs: 1))
                .ToArray();
            await VerifiedBatchTool.RunVerifiedSteps(
                store, new SessionTarget(), steps, Environment.ProcessId, dryRun, cancellationToken: token);
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
        try
        {
            ApplicationProfiles profiles = new(directory);
            (string path, string version, string hash) = ApplicationProfiles.Fingerprint(Environment.ProcessId);
            profiles.Save(new ApplicationProfile(
                ProfileName, path, version, hash,
                expectations.Select(expect => new ProfileStep(locator, "activate", expect)).ToArray()));
            await ApplicationProfileTool.Run(
                profiles, store, new SessionTarget(), ProfileName, processId: Environment.ProcessId, dryRun: dryRun,
                cancellationToken: token);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (SceneStore Store, FakeSceneDriver Driver) Arrange()
    {
        SceneServices baseline = SceneServices.Default;
        FakeSceneDriver driver = new();
        SceneServices services = new(
            driver, baseline.Windows, baseline.ManagedState, baseline.ElementState,
            baseline.WebView2, baseline.Capture, baseline.Invoker, baseline.VisualDiffer, baseline.Ocr,
            baseline.Profiles, new SessionMemory())
        {
            EvaluateSessionLock = () => null,
            EvaluateYield = () => null,
        };
        return (new SceneStore(services), driver);
    }
}
