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
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A handle of another process is refused by naming its owner.</summary>
public sealed class WindowOwnerAdviceTests
{
    private const int TargetPid = 999_999_810;
    private const int OwnerPid = 999_999_811;
    private const long Handle = 33;
    private const string Advice = "pass processId=";

    private static SessionTarget Targeting()
    {
        SessionTarget target = new();
        target.Set(TargetPid, "editor");
        return target;
    }

    private static OperationResult Resolve(int? processId)
    {
        using GuardrailScope scope = new GuardrailScope()
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessIdsVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, null)
            .Set(ToolAccessPolicy.DeniedProcessNamesVariable, null);
        ToolAccessPolicy.IsOwnHost = _ => false;
        WindowTargetResolver.TryResolve(
            Targeting(), processId, Handle, _ => OwnerPid, out _, out OperationResult? refusal)
            .Should().BeFalse();
        return refusal!;
    }

    [Fact]
    public void The_refusal_names_the_owner()
    {
        OperationResult refusal = WindowHandleCheck.Refusal(Handle, TargetPid, OwnerPid)!;

        refusal.Error.Should().Be($"Window {Handle} belongs to process {OwnerPid}, not to process {TargetPid}.");
        JsonSerializer.SerializeToElement(refusal.Data).GetProperty("ownerProcessId").GetInt32()
            .Should().Be(OwnerPid);
    }

    [Fact]
    public void The_session_target_gets_the_advice()
    {
        OperationResult refusal = Resolve(processId: null);

        refusal.Error.Should().Contain($"Process {TargetPid} is the session target.")
            .And.Contain(Advice + OwnerPid).And.Contain("list the windows again");
    }

    [Fact]
    public void A_process_named_by_the_caller_gets_no_advice() =>
        Resolve(TargetPid).Error.Should().NotContain(Advice);
}
