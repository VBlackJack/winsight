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

/// <summary>What a read guard asks about a window; replaced by fakes in tests.</summary>
internal sealed record WindowProbes(
    Func<IntPtr, int, bool> IsResponding,
    Func<IntPtr, bool> Exists,
    Func<IntPtr, uint> ThreadOf,
    Func<long> Milliseconds)
{
    public static WindowProbes Native { get; } = new(
        static (window, timeoutMs) => NativeWindowFocusBackend.Instance.IsResponding(window, timeoutMs),
        static window => NativeWindowFocusBackend.Instance.Bounds(window) is not null,
        static window => NativeWindowFocusBackend.Instance.ThreadOf(window),
        static () => Environment.TickCount64);
}

/// <summary>
/// Watches the reads of one window on the current thread, and ends them by an
/// exception once the window does not answer: a fallback value for such a window
/// would pass for a fact. Never to be left open around code that acts.
/// A timeout ends the walk without a probe, although the part that did not answer may belong to
/// another thread than the window: else such a part costs one limit per element.
/// </summary>
internal sealed class WindowReadGuard : IDisposable
{
    /// <summary>The connection limit of UI Automation: a read this long may have met a silent window.</summary>
    internal const int SlowReadMs = 2000;

    internal const int ProbeTimeoutMs = 250;

    /// <summary>
    /// The patience of a capture, for a window that has just returned a value or is about to be
    /// read once: an application busy in bursts is not silent.
    /// </summary>
    internal const int BusyProbeTimeoutMs = 5000;

    private const string Consequence = "its content cannot be read";

    [ThreadStatic]
    private static WindowReadGuard? _current;

    private readonly WindowReadGuard? _previous;
    private readonly IntPtr _window;
    private readonly int _processId;
    private readonly WindowProbes _probes;

    public WindowReadGuard(IntPtr window, int processId, WalkHealth? health = null, WindowProbes? probes = null)
    {
        _window = window;
        _processId = processId;
        _probes = probes ?? WindowProbes.Native;
        Health = health;
        _previous = _current;
        _current = this;
    }

    public static WindowReadGuard? Current => _current;

    /// <summary>The health of the walk these reads belong to, when there is one.</summary>
    public WalkHealth? Health { get; }

    public long Now => _probes.Milliseconds();

    /// <summary>
    /// To be called after each read. Throws <see cref="TargetNotRespondingException"/>
    /// when the window did not answer. True when the read was slow although the
    /// window answers again, so that an empty result cannot be trusted.
    /// </summary>
    public bool After(long startedAt, Exception? exception = null)
    {
        bool timedOut = exception is not null && UiaFailures.IsTimeout(exception);
        if (!timedOut)
        {
            if (Now - startedAt < SlowReadMs) return false;
            int patienceMs = exception is null ? BusyProbeTimeoutMs : ProbeTimeoutMs;
            if (_probes.IsResponding(_window, patienceMs)) return true;
        }
        // A window that closed is an ordinary failed read, not a silent one.
        if (!_probes.Exists(_window)) return false;
        throw new TargetNotRespondingException(_window.ToInt64(), _processId, Consequence);
    }

    /// <summary>One read that lets its own failure out.</summary>
    public T Read<T>(Func<T> read) => Read(read, out _);

    private T Read<T>(Func<T> read, out bool slow)
    {
        long started = Now;
        T value;
        try
        {
            value = read();
        }
        catch (Exception ex) when (ex is not TargetNotRespondingException)
        {
            After(started, ex);
            throw;
        }
        slow = After(started);
        return value;
    }

    /// <summary>A read watched by the current guard, when there is one.</summary>
    public static T Watch<T>(Func<T> read) => _current is { } guard ? guard.Read(read) : read();

    /// <summary>A watched list of children, which the health of the guard loses when it is slow and empty.</summary>
    public static T[] WatchChildren<T>(Func<T[]> read)
    {
        if (_current is not { } guard) return read();
        T[] children = guard.Read(read, out bool slow);
        if (slow && children.Length == 0) guard.Health?.DropEmptyChildren();
        return children;
    }

    /// <summary>Runs a call that acts with no guard open, and opens it again after.</summary>
    public static void Suspend(Action act)
    {
        WindowReadGuard? open = _current;
        _current = null;
        try
        {
            act();
        }
        finally
        {
            _current = open;
        }
    }

    public void Dispose() => _current = _previous;
}
