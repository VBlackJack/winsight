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

namespace Winsight.Core.Modules.UserActivity;

/// <summary>
/// The failure an agent receives when an action is refused for the state of the
/// desktop, shared by single tools and batch steps.
/// </summary>
public static class UserActivityRefusals
{
    private const string WaitForUserIdleTool = "wait_for_user_idle";

    // Time granted to the person beyond the quiet period asked of them.
    private const int SuggestedWaitMarginMs = 30_000;

    public static OperationResult ToResult(SessionLockRefusal refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal.Code == UserActivityPolicy.StoppedByUserCode
            ? OperationResult.FailureWith(
                refusal.Message,
                new { code = refusal.Code, source = refusal.Source, retryable = false, stoppedSinceUtc = refusal.SinceUtc })
            : OperationResult.FailureWith(
                refusal.Message,
                new { code = refusal.Code, source = refusal.Source });
    }

    public static OperationResult ToResult(YieldRefusal refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        int idleMs = Math.Min(refusal.YieldToUserMs, UserActivityMonitor.MaxIdleMs);
        int timeoutMs = Math.Min(idleMs + SuggestedWaitMarginMs, UserActivityMonitor.MaxWaitTimeoutMs);
        return OperationResult.FailureWith(
            refusal.Message,
            new
            {
                code = UserActivityPolicy.UserActiveCode,
                humanIdleMs = refusal.HumanIdleMs,
                retryAfterMs = refusal.RetryAfterMs,
                suggestedTool = WaitForUserIdleTool,
                suggestedArgs = new { idleMs, timeoutMs },
            });
    }
}
