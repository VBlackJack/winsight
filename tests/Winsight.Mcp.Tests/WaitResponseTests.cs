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

using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Serialization;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>What <c>wait_for_user_idle</c> returns, with and without diagnostics.</summary>
public sealed class WaitResponseTests
{
    [Fact]
    public void Diagnostics_are_off_by_default()
    {
        ParameterInfo parameter = typeof(UserActivityTool)
            .GetMethod(nameof(UserActivityTool.WaitForUserIdle))!
            .GetParameters()
            .Single(p => p.Name == "includeDiagnostics");

        parameter.DefaultValue.Should().Be(false);
        parameter.GetCustomAttribute<DescriptionAttribute>().Should().NotBeNull();
    }

    [Fact]
    public void A_successful_wait_omits_diagnostics()
    {
        JsonElement activity = Activity(OperationResult.OkWith(Wait(idle: true)), includeDiagnostics: false);

        activity.TryGetProperty("diagnostics", out _).Should().BeFalse();
        activity.GetProperty("lastInputSource").GetString().Should().Be(UserActivityMonitor.SourceHuman);
    }

    [Fact]
    public void A_timed_out_wait_keeps_diagnostics_without_input_context_and_recent_inputs()
    {
        OperationResult timedOut = OperationResult.FailureWith("timed_out: still active.", Wait(idle: false));

        JsonElement diagnostics = Activity(timedOut, includeDiagnostics: false).GetProperty("diagnostics");

        diagnostics.GetProperty("inputKind").GetString().Should().Be(UserActivityMonitor.KindMouse);
        diagnostics.TryGetProperty("inputContext", out _).Should().BeFalse();
        diagnostics.TryGetProperty("recentInputs", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Asking_for_diagnostics_returns_them_whole(bool success)
    {
        OperationResult result = success
            ? OperationResult.OkWith(Wait(idle: true))
            : OperationResult.FailureWith("timed_out: still active.", Wait(idle: false));

        JsonElement diagnostics = Activity(result, includeDiagnostics: true).GetProperty("diagnostics");

        diagnostics.GetProperty("recentInputs").GetArrayLength().Should().Be(1);
    }

    private static UserIdleWaitResult Wait(bool idle) => new(
        idle,
        100,
        3_000,
        new UserActivitySnapshot(
            10,
            UserActivityMonitor.SourceHuman,
            10,
            null,
            false,
            null,
            false,
            new UserActivityDiagnostics(
                UserActivityMonitor.KindMouse,
                false,
                null,
                false,
                null,
                new[] { new InputSample(10, null, UserActivityMonitor.SourceHuman, UserActivityMonitor.KindMouse, false, null) })));

    private static JsonElement Activity(OperationResult result, bool includeDiagnostics)
    {
        OperationResult shaped = UserActivityTool.ShapeWaitResult(result, includeDiagnostics);
        shaped.Success.Should().Be(result.Success);
        shaped.Error.Should().Be(result.Error);
        return Data(shaped).GetProperty("activity");
    }

    private static JsonElement Data(OperationResult result) =>
        JsonSerializer.SerializeToElement(result, JsonOptions.Default).GetProperty("data");
}
