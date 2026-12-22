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
using Winsight.Core.Modules.UserActivity;

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Cross-process arbitration within the interactive Windows session; sync and
/// reentrant. The outermost lease also enforces the yield-to-user policy and
/// records its injection window in the session input ledger, so every
/// Winsight process can tell its own input from a human's. A lease taken by
/// <see cref="AcquireWithoutInput"/> does neither, because its holder sends nothing.
/// </summary>
public sealed class DesktopInputLease : IDisposable
{
    private const int DefaultWaitMs = 1000;
    [ThreadStatic] private static int _depth;
    [ThreadStatic] private static bool _withoutInput;
    private readonly Mutex? _mutex;
    private readonly Action? _endInjection;
    private bool _disposed;

    private DesktopInputLease(Mutex? mutex, Action? endInjection = null)
    {
        _mutex = mutex;
        _endInjection = endInjection;
    }

    /// <summary>The desktop state a lease depends on; replaced in tests.</summary>
    internal sealed record Services(Func<string?> CheckSessionLocked, Func<string?> BeginInjection, Action EndInjection)
    {
        // Sample before marking the injection, so the input that preceded it
        // is recorded as human even when the yield policy is off.
        public static readonly Services Default = new(
            UserActivityPolicy.CheckSessionLocked,
            () => UserActivityMonitor.BeginSessionInjection(
                humanIdleMs => UserActivityPolicy.CheckYield(UserActivityPolicy.YieldToUserMs, () => humanIdleMs)),
            () => InputLedger.MarkInjectionEnd(UserActivityMonitor.TickNow()));
    }

    /// <summary>Lease for an action that may send mouse or keyboard input.</summary>
    public static DesktopInputLease Acquire(int timeoutMs = DefaultWaitMs) =>
        Acquire(timeoutMs, sendsInput: true, Services.Default);

    /// <summary>
    /// Lease for an action that sends no mouse or keyboard input. It still excludes
    /// other Winsight processes and refuses a locked session, but a person using the
    /// desktop does not stop it. It leaves the input ledger alone: an injection
    /// window would make the person's own input read as Winsight's.
    /// </summary>
    public static DesktopInputLease AcquireWithoutInput(int timeoutMs = DefaultWaitMs) =>
        Acquire(timeoutMs, sendsInput: false, Services.Default);

    internal static DesktopInputLease Acquire(int timeoutMs, bool sendsInput, Services services)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMs);
        if (_depth > 0)
        {
            if (sendsInput && _withoutInput)
            {
                // The outer lease never checked whether a person is active.
                throw new InvalidOperationException("Input cannot be sent under a desktop lease taken without input.");
            }
            _depth++;
            return new DesktopInputLease(null);
        }
        using Process process = Process.GetCurrentProcess();
        Mutex mutex = new(false, $@"Local\Winsight.DesktopInput.{process.SessionId}");
        bool acquired;
        try { acquired = mutex.WaitOne(timeoutMs); }
        catch (AbandonedMutexException) { acquired = true; }
        catch { mutex.Dispose(); throw; }
        if (!acquired)
        {
            mutex.Dispose();
            throw new TimeoutException("desktop_busy: another Winsight instance is using this desktop. Observe again before retrying.");
        }
        string? refusal;
        try
        {
            // Refuse immediately when the Windows desktop session is locked.
            refusal = services.CheckSessionLocked();
            if (refusal is null && sendsInput)
            {
                refusal = services.BeginInjection();
            }
        }
        catch
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            throw;
        }
        if (refusal is not null)
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            throw new InvalidOperationException(refusal);
        }
        _depth = 1;
        _withoutInput = !sendsInput;
        return new DesktopInputLease(mutex, sendsInput ? services.EndInjection : null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _depth--;
        if (_mutex is not null)
        {
            _withoutInput = false;
            _endInjection?.Invoke();
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }
}
