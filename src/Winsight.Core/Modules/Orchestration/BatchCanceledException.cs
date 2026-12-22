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

using Winsight.Core.Models;

namespace Winsight.Core.Modules.Orchestration;

/// <summary>
/// A batch the caller gave up on. It carries what had already run, so that the
/// caller can learn which input was sent instead of retrying blindly.
/// </summary>
public sealed class BatchCanceledException(
    BatchResult partial,
    int? interruptedAtIndex,
    OperationCanceledException cause,
    CancellationToken cancellationToken)
    : OperationCanceledException(cause.Message, cause, cancellationToken)
{
    /// <summary>The journal of the steps that ran.</summary>
    public BatchResult Partial { get; } = partial;

    /// <summary>The step in progress when the cancellation came, or null between two steps.</summary>
    public int? InterruptedAtIndex { get; } = interruptedAtIndex;
}
