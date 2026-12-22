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
using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.E2E;

/// <summary>
/// Real input followed by another input lease: Winsight must keep calling its own
/// input its own. A person's idle time is compared with the one read before the
/// first action, so input made on the machine before the scenario does not matter.
/// </summary>
[Trait("Category", "E2E")]
public class OwnInputAttributionScenarioTests
{
    private const string IncrementButtonId = "IncrementButton";
    private const string ReadyLabelId = "CountLabel";
    private const string TypedText = "123";

    // Far beyond the attribution margin, so the next lease cannot cover the earlier input.
    private const int BetweenLeasesMs = 500;

    // Together longer than one background sampling period.
    private const int Reads = 6;
    private const int BetweenReadsMs = 120;

    // Coarseness of the system tick counter.
    private const int TickToleranceMs = 50;

    [Fact]
    public void A_click_stays_winsight_after_a_lease_that_sends_nothing() =>
        AssertOwnInputStaysWinsight((invoker, processId) =>
        {
            OperationResult buttonState = new ElementStateReader().Read(
                processId, new ElementLocator(AutomationId: IncrementButtonId));
            buttonState.Success.Should().BeTrue(buttonState.Error);
            ElementState button = (ElementState)buttonState.Data!;

            OperationResult click = invoker.ClickPoint(
                processId, button.X + button.Width / 2, button.Y + button.Height / 2, windowRelative: false);
            click.Success.Should().BeTrue(click.Error);
        });

    [Fact]
    public void Typed_keys_stay_winsight_after_a_lease_that_sends_nothing() =>
        AssertOwnInputStaysWinsight((invoker, processId) =>
        {
            OperationResult typed = invoker.TypeKeys(processId, TypedText);
            typed.Success.Should().BeTrue(typed.Error);
        });

    private static void AssertOwnInputStaysWinsight(Action<ActionInvoker, int> sendInput)
    {
        string executablePath = SampleAppLocator.ResolveExecutablePath();
        File.Exists(executablePath).Should().BeTrue(
            $"the sample app must be built before running E2E tests (looked at: {executablePath})");

        using Process process = Process.Start(new ProcessStartInfo(executablePath) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Failed to start sample app.");

        try
        {
            ElementWaiter waiter = new();
            OperationResult appeared = waiter.Wait(
                process.Id, new ElementLocator(AutomationId: ReadyLabelId), WaitCondition.Exists);
            appeared.Success.Should().BeTrue(appeared.Error);

            using UserActivityMonitor monitor = new();
            long baselineIdleMs = monitor.Read().HumanIdleMs ?? 0;
            Stopwatch sinceBaseline = Stopwatch.StartNew();

            ActionInvoker invoker = new();
            sendInput(invoker, process.Id);
            Thread.Sleep(BetweenLeasesMs);

            // The Invoke pattern takes a lease and sends no input.
            OperationResult invoked = invoker.Click(process.Id, new ElementLocator(AutomationId: IncrementButtonId));
            invoked.Success.Should().BeTrue(invoked.Error);

            for (int read = 0; read < Reads; read++)
            {
                Thread.Sleep(BetweenReadsMs);
                long elapsedMs = sinceBaseline.ElapsedMilliseconds;
                UserActivitySnapshot activity = monitor.Read();

                activity.LastInputSource.Should().Be(UserActivityMonitor.SourceWinsight);
                // Null means no person was ever seen, which is as idle as it gets.
                (activity.HumanIdleMs ?? long.MaxValue).Should().BeGreaterThanOrEqualTo(
                    baselineIdleMs + elapsedMs - TickToleranceMs);
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
