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
using Winsight.Core.Models;
using Winsight.Core.Modules.UserActivity;
using Winsight.Core.Modules.VisualRegression;

namespace Winsight.Mcp.Tools;

/// <summary>
/// Optional ceiling on how long one call may wait, for clients that give up on a
/// request: when <see cref="MaxCallVariable"/> holds 1000 or more, waiting tools
/// answer before it. Unset, zero or invalid disables it.
/// </summary>
internal static class CallCapPolicy
{
    public const string MaxCallVariable = "WINSIGHT_MAX_CALL_MS";
    public const string CappedCode = "call_capped";
    private const int MinCapMs = 1_000;

    public static int? CapMs => Parse(Environment.GetEnvironmentVariable(MaxCallVariable));

    internal static int? Parse(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value >= MinCapMs
            ? value
            : null;

    /// <summary>The cap that shortens a wait of <paramref name="requestedMs"/>, or null when it fits.</summary>
    public static int? CapFor(int requestedMs) => CapMs is int cap && requestedMs > cap ? cap : null;

    /// <summary>
    /// Turn the timeout of a shortened wait into a <c>call_capped</c> failure.
    /// Anything else, and every result of an uncapped call, is returned unchanged.
    /// </summary>
    public static OperationResult Report(OperationResult result, int? capMs, int requestedMs)
    {
        long? waitedMs = result.Data switch
        {
            WaitOutcome { ConditionMet: false } wait => wait.ElapsedMs,
            VisualWaitResult { Met: false } visual => visual.ElapsedMs,
            UserIdleWaitResult { Idle: false } idle => idle.WaitedMs,
            _ => null,
        };
        return capMs is int cap && !result.Success && waitedMs is long waited
            ? Capped(cap, requestedMs, waited, result.Data)
            : result;
    }

    /// <summary>
    /// The <c>call_capped</c> failure itself. <paramref name="advice"/> replaces the
    /// default when calling the same tool again would repeat an action.
    /// </summary>
    public static OperationResult Capped(
        int capMs, int requestedMs, long waitedMs, object? last, string? advice = null, string? retryWith = null) =>
        OperationResult.FailureWith(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{CappedCode}: stopped after {waitedMs} ms of the {requestedMs} ms requested because " +
                $"{MaxCallVariable} is {capMs}. {advice ?? "Call again to keep waiting."}"),
            new { code = CappedCode, waitedMs, requestedMs, retryable = true, retryWith, last });
}
