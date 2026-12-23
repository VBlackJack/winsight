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
    private readonly HashSet<uint> _silentThreads = [];
    private bool _truncated;

    public ClassifiedFailure? Failure { get; private set; }

    public bool Complete => Failure is null && !_truncated;

    public bool Truncated => _truncated;

    /// <summary>A size limit cut the walk short.</summary>
    public void Truncate() => _truncated = true;

    public void Drop(Exception exception)
    {
        NotResponding ??= exception as TargetNotRespondingException;
        Failure ??= FailureClassifier.Classify(exception);
    }

    /// <summary>The first window of the walk that did not answer.</summary>
    public TargetNotRespondingException? NotResponding { get; private set; }

    /// <summary>A silent window; the others of its UI thread will not answer either.</summary>
    public void DropSilent(TargetNotRespondingException exception, uint thread)
    {
        Drop(exception);
        _silentThreads.Add(thread);
    }

    /// <summary>
    /// A window whose read was not answered. Its thread is silent only when the window itself
    /// does not answer now: the part that timed out may belong to another thread.
    /// </summary>
    public void DropSilent(TargetNotRespondingException exception, IntPtr window, WindowProbes probes)
    {
        if (probes.IsResponding(window, WindowReadGuard.ProbeTimeoutMs)) Drop(exception);
        else DropSilent(exception, probes.ThreadOf(window));
    }

    public bool IsOnSilentThread(IntPtr window, WindowProbes probes) =>
        _silentThreads.Count > 0 && _silentThreads.Contains(probes.ThreadOf(window));

    /// <summary>A slow and empty list of children may hide a whole branch.</summary>
    public void DropEmptyChildren() =>
        Drop(new TimeoutException("A slow read of the children of an element returned none."));

    /// <summary>Run one read; a transient UIA failure is recorded and returns false.</summary>
    public bool TryRead<T>(Func<T> read, out T value)
    {
        WindowReadGuard? guard = WindowReadGuard.Current;
        long started = guard?.Now ?? 0;
        try
        {
            value = read();
            // Only a list of children is read as an array here.
            if (guard?.After(started) == true && value is Array { Length: 0 }) DropEmptyChildren();
            return true;
        }
        catch (Exception ex) when (UiaFailures.IsTransient(ex))
        {
            guard?.After(started, ex);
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
        WindowReadGuard? guard = WindowReadGuard.Current;
        long started = guard?.Now ?? 0;
        try
        {
            return TryRead(read, out value);
        }
        catch (Exception ex) when (SafeUiaProperties.IsIgnorableUiaException(ex))
        {
            guard?.After(started, ex);
            Drop(ex);
            value = default!;
            return false;
        }
    }

    /// <summary>A sentence to append to an error, or nothing for a complete walk.</summary>
    public string Describe() => NotResponding is { } silent
        ? $" {silent.Message}"
        : Failure is { } failure
        ? $" The UI Automation walk was incomplete ({failure.Code} from {failure.Cause})."
        : _truncated ? " The UI Automation walk was cut short by a size limit." : string.Empty;
}
