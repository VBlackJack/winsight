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

namespace Winsight.Core.Modules.UserActivity;

/// <summary>
/// What every Winsight process in the session knows about recent input: the
/// last injection window (start and end ticks, and whether one is in progress),
/// the most recent input already attributed to a human, the ticks just before and
/// just after the latest physical dispatch, and the one input tick a later lease
/// confirmed as Winsight's own. Ticks are the
/// 32-bit millisecond counter that <c>GetLastInputInfo</c> reports.
/// </summary>
internal readonly record struct LedgerState(
    bool HasInjection,
    bool InjectionActive,
    uint InjectionStartTick,
    uint InjectionEndTick,
    bool HasHuman,
    uint HumanTick,
    bool HasDispatch = false,
    uint DispatchStartTick = 0,
    uint DispatchEndTick = 0,
    bool HasSettled = false,
    uint SettledTick = 0);

/// <summary>Whether the last input came from Winsight, and the tick of the last human input when known.</summary>
internal readonly record struct InputAttribution(bool LastInputIsWinsight, uint? HumanTick);

/// <summary>
/// Decides whether the last input Windows saw was injected by Winsight. Without
/// a low-level hook (which endpoint products flag) the only evidence is time:
/// input that falls inside a Winsight injection window, widened by a small
/// margin, or that a later lease settled as its own, is Winsight's; anything
/// else is a human's. A human input made during
/// an injection is masked by it, and input injected by another tool counts as
/// human. All arithmetic tolerates the 49.7-day wrap of the tick counter.
/// </summary>
internal static class InputAttributor
{
    /// <summary>Slack around an injection window for input the system timestamps late.</summary>
    public const uint InjectionMarginMs = 50;

    /// <summary>How far ahead of <c>now</c> a tick may be and still be read as just now.</summary>
    public const uint FutureToleranceMs = 60_000;

    /// <summary>An injection marked active for longer than this is a crashed holder, not live input.</summary>
    public const uint StaleInjectionMs = 60_000;

    /// <summary>
    /// Milliseconds elapsed from <paramref name="tick"/> to <paramref name="now"/>, across a wrap.
    /// Input and ledger are read after <paramref name="now"/>, so a tick may be slightly
    /// ahead of it: that is age zero, not a wrap of 49 days.
    /// </summary>
    public static uint AgeMs(uint now, uint tick) =>
        unchecked(tick - now) <= FutureToleranceMs ? 0 : unchecked(now - tick);

    /// <summary>
    /// The input tick a lease about to start may record as Winsight's for good, or
    /// null. Once the new window replaces the old one, time alone would call our own
    /// last input human. Only input beside a real send qualifies: what a person did
    /// elsewhere in a window (a hover hold, a paste delay) resurfaces as theirs.
    /// </summary>
    public static uint? SettledTick(
        uint lastInputTick,
        bool lastInputIsWinsight,
        LedgerState ledger,
        HookInputState hook)
    {
        if (ledger.HasSettled && lastInputTick == ledger.SettledTick)
        {
            return lastInputTick;
        }
        if (!lastInputIsWinsight || !BesideDispatch(lastInputTick, ledger))
        {
            return null;
        }
        bool hardware = hook.HasHardwareEvent &&
            Math.Abs((long)SignedMs(hook.LastHardwareTick, lastInputTick)) <= InjectionMarginMs;
        return hardware ? null : lastInputTick;
    }

    /// <summary>
    /// Whose the last input was. During a silent wait (see <see cref="SilentWait"/>)
    /// an input newer than <paramref name="silentSince"/> is Winsight's only beside a
    /// recorded send, whose tick may be published late: the open window is no proof.
    /// </summary>
    public static InputAttribution Attribute(
        uint now, uint lastInputTick, LedgerState ledger, uint? silentSince = null)
    {
        bool winsight = ledger.HasSettled && lastInputTick == ledger.SettledTick;
        if (!winsight && silentSince is uint before && SignedMs(before, lastInputTick) > 0)
        {
            winsight = BesideDispatch(lastInputTick, ledger);
        }
        else if (!winsight && ledger.HasInjection)
        {
            long inputAge = AgeMs(now, lastInputTick);
            long startAge = AgeMs(now, ledger.InjectionStartTick);
            bool atOrAfterStart = inputAge <= startAge + InjectionMarginMs;
            bool active = ledger.InjectionActive && SilenceMs(now, ledger) <= StaleInjectionMs;
            if (active)
            {
                winsight = atOrAfterStart;
            }
            else
            {
                long endAge = AgeMs(now, ledger.InjectionEndTick);
                winsight = atOrAfterStart && inputAge + InjectionMarginMs >= endAge;
            }
        }

        if (!winsight)
        {
            return new InputAttribution(false, lastInputTick);
        }
        return new InputAttribution(true, ledger.HasHuman ? ledger.HumanTick : null);
    }

    private static bool BesideDispatch(uint tick, LedgerState ledger) =>
        ledger.HasDispatch &&
        SignedMs(ledger.DispatchStartTick, tick) >= -(int)InjectionMarginMs &&
        SignedMs(tick, ledger.DispatchEndTick) >= -(int)InjectionMarginMs;

    // How long the open window has shown no sign of life: since its start, or
    // since its latest send when that send belongs to it, so that a long lease is
    // not mistaken for a crashed one.
    private static uint SilenceMs(uint now, LedgerState ledger)
    {
        uint sinceStart = AgeMs(now, ledger.InjectionStartTick);
        return ledger.HasDispatch && SignedMs(ledger.InjectionStartTick, ledger.DispatchEndTick) >= 0
            ? Math.Min(sinceStart, AgeMs(now, ledger.DispatchEndTick))
            : sinceStart;
    }

    private static int SignedMs(uint from, uint to) => unchecked((int)(to - from));
}
