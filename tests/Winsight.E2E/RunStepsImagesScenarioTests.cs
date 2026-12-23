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
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.E2E;

[Trait("Category", "E2E")]
public sealed class RunStepsImagesScenarioTests
{
    private const string MainTitle = "Winsight Sample - Counter";
    private const int ExitTimeoutMs = 5000;

    [Fact]
    public void A_screenshot_step_comes_back_as_an_image()
    {
        using Process process = Process.Start(
            new ProcessStartInfo(SampleAppLocator.ResolveExecutablePath()) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Failed to start sample app.");
        try
        {
            new ElementWaiter().Wait(
                    process.Id, new ElementLocator(AutomationId: "IncrementButton"), WaitCondition.Exists,
                    cancellationToken: TestContext.Current.CancellationToken)
                .Success.Should().BeTrue();
            StepRunner runner = new(
                new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), new WindowCapture());

            CallToolResult result = RunStepsTool.RunStepsWithImages(
                runner, new DiagnosticsObserver(), new SessionTarget(),
                [new BatchStep("screenshot", WindowTitle: MainTitle)], processId: process.Id,
                cancellationToken: TestContext.Current.CancellationToken);

            result.Content.OfType<ImageContentBlock>().Should().ContainSingle();
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(ExitTimeoutMs);
            }
        }
    }
}
