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
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.VisualRegression;

namespace Winsight.Core.Modules.Orchestration;

/// <summary>The steps of a batch that take time, replaced by scripted ones in tests.</summary>
internal interface IStepWaits
{
    OperationResult Element(
        int processId,
        BatchStep step,
        ElementLocator locator,
        WaitCondition condition,
        int? maxWaitMs,
        CancellationToken cancellationToken);

    OperationResult VisualChange(
        int processId,
        BatchStep step,
        VisualWaitOptions options,
        Bitmap? reference,
        CancellationToken cancellationToken);

    OperationResult VisualStable(
        int processId,
        BatchStep step,
        VisualWaitOptions options,
        CancellationToken cancellationToken);

    OperationResult Hover(
        int processId,
        BatchStep step,
        ElementLocator locator,
        int? maxWaitMs,
        CancellationToken cancellationToken);

    Bitmap CaptureReference(int processId, BatchStep wait);

    OperationResult HoverPoint(int processId, BatchStep step, bool windowRelative, WindowIdentity? expectedWindow);

    /// <summary>The same hover, asking <paramref name="raised"/> once the window was brought forward.</summary>
    OperationResult HoverPoint(
        int processId, BatchStep step, bool windowRelative, WindowIdentity? expectedWindow,
        RaisedWindowCheck? raised) =>
        HoverPoint(processId, step, windowRelative, expectedWindow);
}
