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

namespace Winsight.Mcp.Tests;

/// <summary>A runner whose wait steps are scripted, so that batch tests never touch the desktop.</summary>
internal sealed class ScriptedWaits : IStepWaits
{
    public int Calls { get; private set; }

    /// <summary>The outcome of the nth wait step, counted from 1.</summary>
    public Func<int, CancellationToken, OperationResult> Script { get; set; } = (_, _) => OperationResult.Ok();

    /// <summary>Called on each foreground read, which happens outside any step.</summary>
    public Action OnForegroundRead { get; set; } = () => { };

    public StepRunner Runner() =>
        new(new ActionInvoker(), new ElementWaiter(), new ElementStateReader(), new WindowCapture(),
            new NoForeground(this), this, () => null, () => null);

    public OperationResult Element(
        int processId, BatchStep step, ElementLocator locator, WaitCondition condition, int? maxWaitMs,
        CancellationToken cancellationToken) => Script(++Calls, cancellationToken);

    public OperationResult VisualChange(
        int processId, BatchStep step, VisualWaitOptions options, Bitmap? reference,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public OperationResult VisualStable(
        int processId, BatchStep step, VisualWaitOptions options,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public OperationResult Hover(
        int processId, BatchStep step, ElementLocator locator, int? maxWaitMs,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    public Bitmap CaptureReference(int processId, BatchStep wait) => throw new NotSupportedException();

    public OperationResult HoverPoint(
        int processId, BatchStep step, bool windowRelative, WindowIdentity? expectedWindow) =>
        throw new NotSupportedException();

    private sealed class NoForeground(ScriptedWaits owner) : IForegroundReader
    {
        public ForegroundSample Read()
        {
            owner.OnForegroundRead();
            return default;
        }

        public bool Exists(long handle) => true;
    }
}

/// <summary>Points the trace directory at a fresh folder and removes it afterwards.</summary>
internal sealed class TraceDirectory : IDisposable
{
    private readonly string? _before =
        Environment.GetEnvironmentVariable(Tools.TraceRecorder.TraceDirectoryVariable);

    public TraceDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable(Tools.TraceRecorder.TraceDirectoryVariable, Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Tools.TraceRecorder.TraceDirectoryVariable, _before);
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
