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
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>
/// backgroundOnly on click_element, type_text and select_item: which guards still
/// apply. The locator matches nothing, so no call here can reach a window.
/// </summary>
public sealed class BackgroundPrimitiveToolTests : IDisposable
{
    private const string Missing = "winsight-tests-missing-element";
    private const string Click = "click_element";
    private const string Type = "type_text";
    private const string Select = "select_item";
    private const long HumanIdleMs = 10;
    private const int YieldMs = 60_000;

    private readonly Func<SessionLockRefusal?> _readSessionLock = ToolAccessPolicy.ReadSessionLock;
    private readonly Func<YieldRefusal?> _readYield = ToolAccessPolicy.ReadYield;
    private readonly GuardrailScope _scope;

    public BackgroundPrimitiveToolTests()
    {
        _scope = new GuardrailScope()
            .Set(ToolAccessPolicy.DryRunVariable, null)
            .Set(ToolAccessPolicy.AllowOwnHostVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessIdsVariable, null)
            .Set(ToolAccessPolicy.AllowedProcessNamesVariable, null)
            .Set(ToolAccessPolicy.DeniedProcessNamesVariable, null);
        ToolAccessPolicy.IsOwnHost = _ => false;
        ToolAccessPolicy.ReadSessionLock = () => UserActivityPolicy.EvaluateStop();
        ToolAccessPolicy.ReadYield = () => new YieldRefusal("user_active: forced by the test.", HumanIdleMs, YieldMs);
    }

    public void Dispose()
    {
        ToolAccessPolicy.ReadSessionLock = _readSessionLock;
        ToolAccessPolicy.ReadYield = _readYield;
        _scope.Dispose();
    }

    [Theory]
    [InlineData(Click)]
    [InlineData(Type)]
    [InlineData(Select)]
    public void An_active_person_refuses_the_normal_call_and_not_the_background_one(string tool)
    {
        UnlockedSession.Require();

        JsonElement normal = Call(tool, backgroundOnly: false);
        JsonElement background = Call(tool, backgroundOnly: true);

        GuardrailScope.Code(normal).Should().Be(UserActivityPolicy.UserActiveCode);
        // Past the guard: the call reached the element search.
        background.GetProperty("success").GetBoolean().Should().BeFalse();
        background.GetProperty("error").GetString().Should()
            .NotContain(UserActivityPolicy.UserActiveCode).And.Contain($"process {Environment.ProcessId}");
    }

    [Theory]
    [InlineData(Click)]
    [InlineData(Type)]
    [InlineData(Select)]
    public void The_stop_switch_refuses_a_background_call(string tool)
    {
        _scope.Stop.Set();

        GuardrailScope.Code(Call(tool, backgroundOnly: true)).Should().Be(UserActivityPolicy.StoppedByUserCode);
    }

    [Theory]
    [InlineData(Click)]
    [InlineData(Type)]
    [InlineData(Select)]
    public void A_locked_session_refuses_a_background_call(string tool)
    {
        ToolAccessPolicy.ReadSessionLock = () => new SessionLockRefusal("session_locked: forced by the test.", "test");

        GuardrailScope.Code(Call(tool, backgroundOnly: true)).Should().Be(UserActivityPolicy.SessionLockedCode);
    }

    [Theory]
    [InlineData(Click)]
    [InlineData(Type)]
    [InlineData(Select)]
    public void A_protected_host_refuses_a_background_call(string tool)
    {
        ToolAccessPolicy.IsOwnHost = _ => true;

        GuardrailScope.Code(Call(tool, backgroundOnly: true)).Should().Be(ToolAccessPolicy.OwnHostProtectedCode);
    }

    [Theory]
    [InlineData(Click)]
    [InlineData(Type)]
    [InlineData(Select)]
    public void A_dry_run_previews_a_background_call(string tool)
    {
        _scope.Set(ToolAccessPolicy.DryRunVariable, "1");

        Call(tool, backgroundOnly: true).GetProperty("data").GetProperty("preview")
            .GetProperty("backgroundOnly").GetBoolean().Should().BeTrue();
        Call(tool, backgroundOnly: false).GetProperty("data").GetProperty("preview")
            .TryGetProperty("backgroundOnly", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("double")]
    [InlineData("right")]
    public void A_double_or_right_click_is_refused_in_the_background(string style)
    {
        JsonElement result = GuardrailScope.Parse(InvokeActionTool.ClickElement(
            new ActionInvoker(), new SessionTarget(), automationId: Missing, clickStyle: style,
            processId: Environment.ProcessId, backgroundOnly: true));

        GuardrailScope.Code(result).Should().Be(ActionInvoker.BackgroundUnsupportedCode);
    }

    [Theory]
    [InlineData(true, false, "focusWindow")]
    [InlineData(false, true, "allowWebView2Input")]
    public void A_keyboard_option_contradicts_background_only(bool focusWindow, bool allowWebView2Input, string named)
    {
        JsonElement result = GuardrailScope.Parse(InvokeActionTool.TypeText(
            new ActionInvoker(), new SessionTarget(), "a", automationId: Missing, focusWindow: focusWindow,
            allowWebView2Input: allowWebView2Input, processId: Environment.ProcessId, backgroundOnly: true));

        GuardrailScope.Code(result).Should().Be("invalid_arguments");
        result.GetProperty("error").GetString().Should().Contain(named);
    }

    [Theory]
    [InlineData(nameof(InvokeActionTool.ClickElement))]
    [InlineData(nameof(InvokeActionTool.TypeText))]
    [InlineData(nameof(InvokeActionTool.SelectItem))]
    public void Background_only_is_the_last_parameter_off_by_default_and_described(string method)
    {
        ParameterInfo last = typeof(InvokeActionTool).GetMethod(method)!.GetParameters()[^1];

        last.Name.Should().Be("backgroundOnly");
        last.DefaultValue.Should().Be(false);
        last.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().Contain(
            "through UI Automation only, without focus, mouse or keyboard, even while the person is using the computer.");
    }

    private static JsonElement Call(string tool, bool backgroundOnly)
    {
        ActionInvoker invoker = new();
        SessionTarget target = new();
        int pid = Environment.ProcessId;
        return GuardrailScope.Parse(tool switch
        {
            Click => InvokeActionTool.ClickElement(
                invoker, target, automationId: Missing, processId: pid, backgroundOnly: backgroundOnly),
            Type => InvokeActionTool.TypeText(
                invoker, target, "a", automationId: Missing, processId: pid, backgroundOnly: backgroundOnly),
            _ => InvokeActionTool.SelectItem(
                invoker, target, itemName: "a", automationId: Missing, processId: pid, backgroundOnly: backgroundOnly),
        });
    }
}
