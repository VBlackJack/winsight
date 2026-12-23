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

using System.Diagnostics;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.E2E;

/// <summary>A scene action of the live driver asks its raised-window check before it acts.</summary>
[Trait("Category", "E2E")]
public sealed class RaisedCheckScenarioTests
{
    private const string WindowTitle = "Winsight Sample - Counter";
    private const string ButtonId = "IncrementButton";
    private const string CounterId = "CountLabel";
    private const string InitialCount = "Count: 0";
    private const string IncrementedCount = "Count: 1";
    private const string Refused = "policy_denied: scripted refusal.";
    private const int CaptureLimit = 200;

    [Theory]
    [InlineData("activate")]
    [InlineData("right_click")]
    public void A_refusing_check_stops_the_action_before_it_is_dispatched(string action)
    {
        using Process process = StartSample();
        try
        {
            List<(int ProcessId, long Window)> asked = [];
            UiaSceneDriver driver = new(raisedCheck: (processId, window) =>
            {
                asked.Add((processId, window));
                return OperationResult.Failure(Refused);
            });
            SceneElement button = Button(driver, process.Id);
            int dispatches = 0;

            OperationResult result = driver.Act(button, Request(action, button), [], () => dispatches++);

            result.Success.Should().BeFalse();
            result.Error.Should().Be(Refused);
            dispatches.Should().Be(0);
            asked.Should().Equal((button.Window.ProcessId, button.Window.Handle));
            CounterName(process.Id).Should().Be(InitialCount);
        }
        finally { Stop(process); }
    }

    [Fact]
    public void An_allowing_check_is_asked_once_and_the_action_succeeds()
    {
        using Process process = StartSample();
        try
        {
            int asked = 0;
            UiaSceneDriver driver = new(raisedCheck: (_, _) =>
            {
                asked++;
                return null;
            });
            SceneElement button = Button(driver, process.Id);
            int dispatches = 0;

            OperationResult result = driver.Act(button, Request("activate", button), [], () => dispatches++);

            result.Success.Should().BeTrue(result.Error);
            dispatches.Should().Be(1);
            asked.Should().Be(1);
            new ElementWaiter().Wait(
                process.Id, new ElementLocator(Name: IncrementedCount), WaitCondition.Exists,
                cancellationToken: TestContext.Current.CancellationToken).Success.Should().BeTrue();
        }
        finally { Stop(process); }
    }

    private static Process StartSample()
    {
        Process process = Process.Start(
            new ProcessStartInfo(SampleAppLocator.ResolveExecutablePath()) { UseShellExecute = false })!;
        new ElementWaiter().Wait(
            process.Id, new ElementLocator(AutomationId: CounterId), WaitCondition.Exists,
            cancellationToken: TestContext.Current.CancellationToken).Success.Should().BeTrue();
        return process;
    }

    private static SceneElement Button(UiaSceneDriver driver, int processId) => driver
        .Capture(processId, WindowTitle, CaptureLimit)
        .Elements.Single(e => e.Locator.AutomationId == ButtonId);

    private static SceneAction Request(string action, SceneElement target) =>
        new("observation", target.Ref, action, new SceneExpectation("any_change"));

    private static string CounterName(int processId) =>
        ((ElementState)new ElementStateReader().Read(processId, new ElementLocator(AutomationId: CounterId)).Data!).Name;

    private static void Stop(Process process)
    {
        if (process.HasExited) return;
        process.Kill();
        process.WaitForExit();
    }
}
