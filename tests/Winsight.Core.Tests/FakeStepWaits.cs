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
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Winsight.Core.Modules.Orchestration;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.VisualRegression;

namespace Winsight.Core.Tests;

/// <summary>Scripted waits, so batch tests never touch the desktop.</summary>
internal sealed class FakeStepWaits : IStepWaits
{
    public List<string> Calls { get; } = new();

    public int? MaxWaitMs { get; private set; }

    public int? VisualTimeoutMs { get; private set; }

    public int? HoldMs { get; private set; }

    public Func<OperationResult> Result { get; set; } = () => OperationResult.Ok();

    public Func<Bitmap> Reference { get; set; } = () => new Bitmap(1, 1);

    public BatchStep? Hovered { get; private set; }

    public WindowIdentity? HoveredWindow { get; private set; }

    public static StepRunner Runner(IStepWaits waits, CaptureStore? captures = null) =>
        new(new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), new WindowCapture(),
            new NoForeground(), waits, () => null, () => null, captures);

    public OperationResult Element(
        int processId,
        BatchStep step,
        ElementLocator locator,
        WaitCondition condition,
        int? maxWaitMs,
        CancellationToken cancellationToken)
    {
        MaxWaitMs = maxWaitMs;
        return Run("wait");
    }

    public OperationResult VisualChange(
        int processId,
        BatchStep step,
        VisualWaitOptions options,
        Bitmap? reference,
        CancellationToken cancellationToken)
    {
        VisualTimeoutMs = options.TimeoutMs;
        return Run("wait_visual_change");
    }

    public OperationResult VisualStable(
        int processId,
        BatchStep step,
        VisualWaitOptions options,
        CancellationToken cancellationToken)
    {
        VisualTimeoutMs = options.TimeoutMs;
        return Run("wait_visual_stable");
    }

    public CancellationToken HoverToken { get; private set; }

    public OperationResult Hover(
        int processId, BatchStep step, ElementLocator locator, int? maxWaitMs, CancellationToken cancellationToken)
    {
        MaxWaitMs = maxWaitMs;
        HoverToken = cancellationToken;
        return Run("hover");
    }

    public Bitmap CaptureReference(int processId, BatchStep wait) => Reference();

    public OperationResult HoverPoint(
        int processId, BatchStep step, bool windowRelative, WindowIdentity? expectedWindow)
    {
        Hovered = step;
        HoveredWindow = expectedWindow;
        HoldMs = step.HoldMs;
        return Run("hover_point");
    }

    private OperationResult Run(string call)
    {
        Calls.Add(call);
        return Result();
    }

    private sealed class NoForeground : IForegroundReader
    {
        public ForegroundSample Read() => default;

        public bool Exists(long handle) => true;
    }
}
