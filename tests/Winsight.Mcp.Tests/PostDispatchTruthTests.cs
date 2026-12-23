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
using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>A process that ends, an exception after dispatch, and a disabled target.</summary>
public sealed class PostDispatchTruthTests
{
    private const string DisabledMessage = "stale: target is disabled.";

    private static readonly SceneExpectation Closed = new("window_closed", WindowTitle: TruthDriver.MainTitle);
    private static readonly SceneExpectation Saved = new("name", "Saved");
    private static readonly TimeSpan ExitLag = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task Window_closed_is_verified_after_a_clean_exit()
    {
        TruthHarness harness = new() { Exit = new ProcessExit(0), Current = [] };

        JsonElement result = await harness.Act(Closed);

        TruthHarness.Status(result).Should().Be("verified", result.ToString());
        result.GetProperty("evidence").GetProperty("processExited").GetBoolean().Should().BeTrue();
        result.GetProperty("evidence").GetProperty("exitCode").GetInt32().Should().Be(0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(null)]
    public async Task A_crash_does_not_verify_window_closed(int? exitCode)
    {
        TruthHarness harness = new() { Exit = new ProcessExit(exitCode), Current = [] };

        JsonElement result = await harness.Act(Closed);

        AssertExited(result);
        result.GetProperty("evidence").TryGetProperty("exitCode", out JsonElement code).Should().Be(exitCode is not null);
        if (exitCode is not null) code.GetInt32().Should().Be(exitCode.Value);
    }

    [Fact]
    public async Task A_menu_item_whose_process_ended_is_not_retried_with_a_click()
    {
        TruthHarness harness = new() { Exit = new ProcessExit(0) };
        harness.Driver.Elements[0] = TruthDriver.Element("e1", "MenuItem", "Save");

        JsonElement result = await harness.Act(Saved);

        AssertExited(result);
        result.ToString().Should().NotContain("click_point");
    }

    [Fact]
    public void A_running_process_has_not_exited()
    {
        using Process self = Process.GetCurrentProcess();
        long started = self.StartTime.ToUniversalTime().Ticks;

        ProcessExitProbe.Read(self, started).Should().BeNull();
        ProcessExitProbe.Read(self, started + 1).Should().Be(new ProcessExit(null));
    }

    [Theory]
    [InlineData("Saved", "verified")]
    [InlineData("Draft", "dispatched_unconfirmed")]
    public async Task An_exception_after_dispatch_is_settled_by_the_postcondition(string name, string status)
    {
        const string failure = "the dialog closed during Invoke";
        TruthHarness harness = new();
        harness.Driver.Pinned = _ => TruthDriver.State(name: name);
        harness.Driver.OnAct = dispatch =>
        {
            dispatch();
            throw new InvalidOperationException(failure);
        };

        JsonElement result = await harness.Act(Saved);

        TruthHarness.Status(result).Should().Be(status, result.ToString());
        result.GetProperty("dispatched").GetBoolean().Should().BeTrue();
        result.GetProperty("evidence").GetProperty("exception").GetString().Should().Be(failure);
    }

    [Theory]
    [InlineData("window_closed", false)]
    [InlineData("window_closed", true)]
    [InlineData("any_change", false)]
    public async Task A_process_dying_after_its_windows_is_waited_for(string kind, bool actThrows)
    {
        TruthHarness harness = new() { Current = [] };
        Stopwatch sinceAct = new();
        harness.Driver.OnAct = dispatch =>
        {
            dispatch();
            sinceAct.Start();
            harness.Driver.Elements.Clear();
            return actThrows ? throw new InvalidOperationException("the call failed") : OperationResult.Ok();
        };
        // The windows are gone at once; the process is seen to end only a moment later.
        harness.UseExitProbe(() => sinceAct.Elapsed >= ExitLag ? new ProcessExit(1) : null);

        JsonElement result = await harness.Act(
            new SceneExpectation(kind, WindowTitle: kind == "window_closed" ? TruthDriver.MainTitle : null));

        AssertExited(result);
    }

    [Fact]
    public async Task A_disabled_target_keeps_its_code_and_suggests_waiting()
    {
        TruthHarness harness = new();
        harness.Driver.OnAct = _ => OperationResult.FailureWith(DisabledMessage, new { code = "target_disabled" });

        JsonElement result = await harness.Act(Saved);

        TruthHarness.Status(result).Should().Be("stale", result.ToString());
        result.GetProperty("message").GetString().Should().Be(DisabledMessage);
        GuardrailScope.Code(result).Should().Be("target_disabled");
        result.GetProperty("hint").GetProperty("suggestedTool").GetString().Should().Be("wait_for_element");
    }

    private static void AssertExited(JsonElement result)
    {
        TruthHarness.Status(result).Should().Be("dispatched_unconfirmed", result.ToString());
        GuardrailScope.Code(result).Should().Be("process_exited");
        result.GetProperty("message").GetString().Should().Contain("process ended");
        result.GetProperty("hint").GetProperty("suggestedTool").GetString().Should().Be("list_windows");
    }
}
