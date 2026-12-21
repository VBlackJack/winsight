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

using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Serialization;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>What an agent receives when an action is refused for the state of the desktop.</summary>
public sealed class RefusalDataTests
{
    private const string YieldMessage = "user_active: human input 350 ms ago.";
    private const string LockMessage = "session_locked: Windows session is locked (source=wts).";

    [Fact]
    public void A_user_active_refusal_carries_the_numbers_needed_to_retry()
    {
        int reads = 0;

        OperationResult? result = ToolAccessPolicy.GuardMutation(
            "click_point",
            null,
            () => (SessionLockRefusal?)null,
            () =>
            {
                reads++;
                return new YieldRefusal(YieldMessage, 350, 5_000);
            });

        reads.Should().Be(1);
        result!.Success.Should().BeFalse();
        result.Error.Should().Be(YieldMessage);
        JsonElement data = Data(result);
        data.GetProperty("code").GetString().Should().Be(UserActivityPolicy.UserActiveCode);
        data.GetProperty("humanIdleMs").GetInt64().Should().Be(350);
        data.GetProperty("retryAfterMs").GetInt32().Should().Be(4_650);
        data.GetProperty("suggestedTool").GetString().Should().Be("wait_for_user_idle");
        data.GetProperty("suggestedArgs").GetProperty("idleMs").GetInt32().Should().Be(5_000);
        data.GetProperty("suggestedArgs").GetProperty("timeoutMs").GetInt32().Should().Be(35_000);
    }

    [Fact]
    public void Suggested_wait_arguments_stay_inside_the_tool_bounds()
    {
        OperationResult? result = ToolAccessPolicy.GuardMutation(
            "click_point",
            null,
            () => (SessionLockRefusal?)null,
            () => new YieldRefusal(YieldMessage, 0, int.MaxValue));

        JsonElement args = Data(result!).GetProperty("suggestedArgs");
        args.GetProperty("idleMs").GetInt32().Should().Be(UserActivityMonitor.MaxIdleMs);
        args.GetProperty("timeoutMs").GetInt32().Should().Be(UserActivityMonitor.MaxWaitTimeoutMs);
    }

    [Fact]
    public void A_session_locked_refusal_names_its_source()
    {
        OperationResult? result = ToolAccessPolicy.GuardMutation(
            "click_point",
            null,
            () => new SessionLockRefusal(LockMessage, UserActivityMonitor.SessionLockSourceWts),
            () => (YieldRefusal?)null);

        result!.Error.Should().Be(LockMessage);
        JsonElement data = Data(result);
        data.GetProperty("code").GetString().Should().Be(UserActivityPolicy.SessionLockedCode);
        data.GetProperty("source").GetString().Should().Be(UserActivityMonitor.SessionLockSourceWts);
    }

    private static JsonElement Data(OperationResult result) =>
        JsonSerializer.SerializeToElement(result, JsonOptions.Default).GetProperty("data");
}
