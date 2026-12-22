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
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.E2E;

/// <summary>
/// Absence needs a complete walk, so the items of a ComboBox that was never
/// opened, which WPF has not realized, must not keep the walk from completing.
/// </summary>
[Trait("Category", "E2E")]
public class ComboBoxAbsenceScenarioTests
{
    private const string ComboBoxId = "OptionSelector";
    private const string AbsentId = "NoSuchElement";
    private const int ShortTimeoutMs = 5_000;

    [Fact]
    public async Task Absence_is_proven_beside_a_never_opened_combo_box()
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
                process.Id, new ElementLocator(AutomationId: ComboBoxId), WaitCondition.Exists,
                cancellationToken: TestContext.Current.CancellationToken);
            appeared.Success.Should().BeTrue(appeared.Error);

            string waited = ElementStateTool.WaitForElement(
                waiter, new SessionTarget(), "not_exists", automationId: AbsentId, timeoutMs: ShortTimeoutMs,
                processId: process.Id, cancellationToken: TestContext.Current.CancellationToken);
            AssertSucceeded(waited);

            string raced = await WaitAnyTool.WaitAny(
                new SceneStore(), new SessionTarget(),
                [new WaitAnyBranch("element_not_exists", Locator: new ElementLocator(AutomationId: AbsentId))],
                timeoutMs: ShortTimeoutMs, processId: process.Id,
                cancellationToken: TestContext.Current.CancellationToken);
            AssertSucceeded(raced);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }
    }

    private static void AssertSucceeded(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("success").GetBoolean().Should().BeTrue(json);
    }
}
