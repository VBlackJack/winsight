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

namespace Winsight.Core.Modules.Clipboard;

/// <summary>
/// One unit of work handed to the clipboard owner thread, and the caller's wait
/// for it. A caller that gives up cancels work that has not started, so an
/// abandoned write cannot land on the clipboard long after its call failed.
/// </summary>
internal sealed class ClipboardWorkItem<T>
{
    private const int Pending = 0;
    private const int Started = 1;
    private const int Abandoned = 2;

    private readonly Func<T> _work;
    private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _state = Pending;

    public ClipboardWorkItem(Func<T> work)
    {
        _work = work;
    }

    /// <summary>Called on the owner thread.</summary>
    public void Run()
    {
        if (Interlocked.CompareExchange(ref _state, Started, Pending) != Pending)
        {
            return;
        }
        try
        {
            _completion.SetResult(_work());
        }
        catch (Exception ex)
        {
            _completion.SetException(ex);
        }
    }

    public T WaitForResult(int timeoutMs)
    {
        // WaitAny does not throw on a faulted task: the original exception is rethrown below, unwrapped.
        Task<T> task = _completion.Task;
        if (Task.WaitAny([task], timeoutMs) < 0)
        {
            bool cancelled = Interlocked.CompareExchange(ref _state, Abandoned, Pending) == Pending;
            throw new TimeoutException(cancelled
                ? $"The clipboard did not answer within {timeoutMs} ms; the operation was cancelled before it started."
                : $"The clipboard did not answer within {timeoutMs} ms; the operation had already started and may still complete.");
        }
        return task.GetAwaiter().GetResult();
    }
}
