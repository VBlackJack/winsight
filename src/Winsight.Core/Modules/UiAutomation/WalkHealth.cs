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

using Winsight.Core.Modules.Diagnostics;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Records what a UIA walk could not read. A walk that lost a branch cannot
/// prove that an element is absent, and the first failure says why.
/// </summary>
internal sealed class WalkHealth
{
    private bool _truncated;

    public ClassifiedFailure? Failure { get; private set; }

    public bool Complete => Failure is null && !_truncated;

    public bool Truncated => _truncated;

    /// <summary>A size limit cut the walk short.</summary>
    public void Truncate() => _truncated = true;

    public void Drop(Exception exception) => Failure ??= FailureClassifier.Classify(exception);

    /// <summary>Run one read; a transient UIA failure is recorded and returns false.</summary>
    public bool TryRead<T>(Func<T> read, out T value)
    {
        try
        {
            value = read();
            return true;
        }
        catch (Exception ex) when (UiaFailures.IsTransient(ex))
        {
            Drop(ex);
            value = default!;
            return false;
        }
    }

    /// <summary>
    /// As <see cref="TryRead{T}"/>, also recording the provider refusals that
    /// <see cref="SafeUiaProperties"/> would otherwise swallow.
    /// </summary>
    public bool TryReadTolerant<T>(Func<T> read, out T value)
    {
        try
        {
            return TryRead(read, out value);
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            Drop(ex);
            value = default!;
            return false;
        }
    }

    /// <summary>A sentence to append to an error, or nothing for a complete walk.</summary>
    public string Describe() => Failure is { } failure
        ? $" The UI Automation walk was incomplete ({failure.Code} from {failure.Cause})."
        : _truncated ? " The UI Automation walk was cut short by a size limit." : string.Empty;
}
