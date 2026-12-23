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

using System.Globalization;

namespace Winsight.Core.Modules.UserActivity;

/// <summary>A <c>user_active</c> refusal: its text and the numbers a caller needs to retry.</summary>
public sealed record YieldRefusal(string Message, long HumanIdleMs, int YieldToUserMs)
{
    /// <summary>How long the person must stay away before the same action is accepted.</summary>
    public int RetryAfterMs => (int)Math.Max(0, YieldToUserMs - HumanIdleMs);
}

/// <summary>
/// A refusal for the state of the desktop: <c>session_locked</c> unless
/// <paramref name="Code"/> says otherwise, with its text and the source that reported it.
/// </summary>
public sealed record SessionLockRefusal(
    string Message, string Source, string Code = UserActivityPolicy.SessionLockedCode, DateTime? SinceUtc = null);

/// <summary>
/// Optional politeness on a shared desktop: when
/// <see cref="YieldToUserVariable"/> holds a positive number of milliseconds,
/// every action that changes the screen fails with <c>user_active</c> while the
/// last human input is more recent than that. Unset, zero or invalid disables it.
/// Background-only actions send no input and are exempt.
/// </summary>
public static class UserActivityPolicy
{
    public const string YieldToUserVariable = "WINSIGHT_YIELD_TO_USER_MS";
    public const string YieldOverrideVariable = "WINSIGHT_YIELD_OVERRIDE";
    public const string InputHookVariable = LowLevelInputHook.InputHookVariable;
    public const string IgnorePeriodicMicroMovesVariable = "WINSIGHT_IGNORE_PERIODIC_MICRO_MOVES";
    public const string PeriodicMicroMoveMaxPxVariable = "WINSIGHT_PERIODIC_MICRO_MOVE_MAX_PX";
    public const string PeriodicMicroMoveTolerancePctVariable = "WINSIGHT_PERIODIC_MICRO_MOVE_TOLERANCE_PCT";
    public const string ActivitySampleMsVariable = "WINSIGHT_ACTIVITY_SAMPLE_MS";
    public const int DefaultPeriodicMicroMoveMaxPx = 15;
    public const int MaxPeriodicMicroMoveMaxPx = 200;
    public const int DefaultPeriodicMicroMoveTolerancePct = 25;
    public const int MinPeriodicMicroMoveTolerancePct = 5;
    public const int MaxPeriodicMicroMoveTolerancePct = 50;
    public const int DefaultActivitySampleMs = 250;
    public const int MinActivitySampleMs = 50;
    public const int MaxActivitySampleMs = 10_000;
    public const string UserActiveCode = "user_active";
    public const string SessionLockedCode = "session_locked";
    public const string StoppedByUserCode = "stopped_by_user";
    private const string StopSource = "stop_file";
    private const string UtcFormat = "yyyy-MM-ddTHH:mm:ssZ";

    public static int? YieldToUserMs => Parse(Environment.GetEnvironmentVariable(YieldToUserVariable));

    public static bool IsInputHookEnabled => LowLevelInputHook.IsEnabledByEnvironment;

    public static bool IsPeriodicMicroMoveFilterEnabled =>
        ParseBool(Environment.GetEnvironmentVariable(IgnorePeriodicMicroMovesVariable));

    public static int PeriodicMicroMoveThresholdPx =>
        ParsePeriodicMicroMoveMaxPx(Environment.GetEnvironmentVariable(PeriodicMicroMoveMaxPxVariable));

    public static double PeriodicMicroMoveRelativeTolerance =>
        ParsePeriodicMicroMoveTolerancePct(Environment.GetEnvironmentVariable(PeriodicMicroMoveTolerancePctVariable)) / 100.0;

    public static int ActivitySampleMs =>
        ParseActivitySampleMs(Environment.GetEnvironmentVariable(ActivitySampleMsVariable));

    internal static int ParsePeriodicMicroMoveMaxPx(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) &&
        value >= 1 &&
        value <= MaxPeriodicMicroMoveMaxPx
            ? value
            : DefaultPeriodicMicroMoveMaxPx;

    internal static int ParsePeriodicMicroMoveTolerancePct(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) &&
        value >= MinPeriodicMicroMoveTolerancePct &&
        value <= MaxPeriodicMicroMoveTolerancePct
            ? value
            : DefaultPeriodicMicroMoveTolerancePct;

    internal static int ParseActivitySampleMs(string? raw)
    {
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            if (value == 0)
            {
                return 0;
            }
            if (value >= MinActivitySampleMs && value <= MaxActivitySampleMs)
            {
                return value;
            }
        }
        return DefaultActivitySampleMs;
    }

    /// <summary>
    /// Host-configured per-session override enabled exclusively by the human
    /// through the server environment (<see cref="YieldOverrideVariable"/>).
    /// Never exposed as a tool argument.
    /// </summary>
    public static bool IsYieldOverridden =>
        ParseBool(Environment.GetEnvironmentVariable(YieldOverrideVariable));

    internal static int? Parse(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0
            ? value
            : null;

    internal static bool ParseBool(string? raw) =>
        string.Equals(raw, "1", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(raw, "on", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when a human input is more recent than the yield threshold.</summary>
    public static bool IsActive(long? humanIdleMs, int? yieldToUserMs) =>
        yieldToUserMs is int threshold && humanIdleMs is long idle && idle < threshold;

    /// <summary>The refusal for a screen-changing action, or null when it may proceed.</summary>
    public static string? CheckYield() => EvaluateYield()?.Message;

    /// <summary>Same decision as <see cref="CheckYield()"/>, with its numbers. Reads activity at most once.</summary>
    public static YieldRefusal? EvaluateYield() =>
        EvaluateYield(YieldToUserMs, UserActivityMonitor.ReadHumanIdleMs, IsYieldOverridden, Console.Error.WriteLine);

    /// <summary>
    /// Refusal when the interactive Windows session is locked, or null when unlocked/unknown.
    /// Never bypassed by <see cref="YieldOverrideVariable"/>.
    /// </summary>
    public static string? CheckSessionLocked() => EvaluateSessionLock()?.Message;

    /// <summary>
    /// Same decision as <see cref="CheckSessionLocked()"/>, with the reporting source.
    /// The person's stop switch is checked first and refused the same way.
    /// </summary>
    public static SessionLockRefusal? EvaluateSessionLock() =>
        EvaluateStop() ?? EvaluateSessionLock(UserActivityMonitor.ReadSessionLock);

    /// <summary>The refusal while the person has stopped Winsight, else null.</summary>
    public static SessionLockRefusal? EvaluateStop() =>
        StopSignal.Current.Read() is { Stopped: true } stop
            ? StopRefusal(stop.SinceUtc, "Nothing was sent.")
            : null;

    /// <summary>The stop refusal, telling in <paramref name="outcome"/> what had been sent.</summary>
    internal static SessionLockRefusal StopRefusal(DateTime? sinceUtc, string outcome)
    {
        string since = sinceUtc?.ToString(UtcFormat, CultureInfo.InvariantCulture) ?? "an unknown time";
        return new SessionLockRefusal(
            $"{StoppedByUserCode}: the person stopped Winsight at {since}. {outcome} " +
            "Do not retry; tell the user and wait.",
            StopSource,
            StoppedByUserCode,
            sinceUtc);
    }

    internal static string? CheckSessionLocked(Func<SessionLockReading> readSessionLock) =>
        EvaluateSessionLock(readSessionLock)?.Message;

    internal static SessionLockRefusal? EvaluateSessionLock(Func<SessionLockReading> readSessionLock)
    {
        SessionLockReading reading = readSessionLock();
        if (reading.Locked != true)
        {
            return null;
        }
        return new SessionLockRefusal(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{SessionLockedCode}: Windows session is locked (source={reading.Source}). Unlock the desktop before dispatching UI input. Read-only tools remain available."),
            reading.Source);
    }

    internal static string? CheckYield(int? yieldToUserMs, Func<long?> readHumanIdleMs) =>
        CheckYield(yieldToUserMs, readHumanIdleMs, IsYieldOverridden, Console.Error.WriteLine);

    internal static string? CheckYield(
        int? yieldToUserMs,
        Func<long?> readHumanIdleMs,
        bool yieldOverridden,
        Action<string>? logOverride = null) =>
        EvaluateYield(yieldToUserMs, readHumanIdleMs, yieldOverridden, logOverride)?.Message;

    internal static YieldRefusal? EvaluateYield(
        int? yieldToUserMs,
        Func<long?> readHumanIdleMs,
        bool yieldOverridden,
        Action<string>? logOverride = null)
    {
        if (yieldToUserMs is not int threshold)
        {
            return null;
        }
        long? idle = readHumanIdleMs();
        if (idle is not long humanIdle || !IsActive(idle, threshold))
        {
            return null;
        }
        if (yieldOverridden)
        {
            logOverride?.Invoke(string.Create(
                CultureInfo.InvariantCulture,
                $"[winsight] yield_override: bypassed {UserActiveCode} (humanIdleMs={idle}, " +
                $"{YieldToUserVariable}={threshold}) because {YieldOverrideVariable} is enabled by host configuration."));
            return null;
        }
        return new YieldRefusal(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{UserActiveCode}: human input {idle} ms ago, under {YieldToUserVariable}={threshold}. " +
                $"Someone is using this desktop: call wait_for_user_idle with a real timeout, then observe_scene again before acting."),
            humanIdle,
            threshold);
    }
}
