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
using FluentAssertions;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class IdleAndBatchWordingTests
{
    private const string After = "after user_active or foreground_changed";
    private const string NotBeforeEach = "check for a person themselves and send nothing";
    private const string WhenUnset = "is not set";

    [Fact]
    public void Wait_for_user_idle_is_described_as_a_recovery_step()
    {
        string description = typeof(UserActivityTool)
            .GetMethod(nameof(UserActivityTool.WaitForUserIdle))!
            .GetCustomAttribute<DescriptionAttribute>()!.Description;

        description.Should().Contain(After)
            .And.Contain(UserActivityPolicy.YieldToUserVariable)
            .And.Contain(NotBeforeEach)
            .And.Contain("do not call it before each action")
            .And.Contain("when it is not set, call it once before the first action on a shared screen")
            .And.Contain("idleMs=3000, timeoutMs=30000");
    }

    [Fact]
    public void The_shared_desktop_recipe_waits_first_only_when_nothing_refuses()
    {
        AgentRecipe recipe = AgentRecipeCatalog.All.Single(r => r.Id == "shared_desktop");
        string steps = string.Join('\n', recipe.Steps);

        steps.Should().Contain(After)
            .And.Contain(UserActivityPolicy.YieldToUserVariable)
            .And.Contain(NotBeforeEach)
            .And.Contain("idleMs=3000, timeoutMs=30000");
        string unset = recipe.Steps.Single(step => step.Contains(WhenUnset, StringComparison.Ordinal));
        unset.Should().Contain(UserActivityPolicy.YieldToUserVariable)
            .And.Contain("wait_for_user_idle")
            .And.Contain("before the first action");
        int first = recipe.Steps.ToList().IndexOf(unset);
        int observe = recipe.Steps.ToList().FindIndex(step => step.StartsWith("observe_scene", StringComparison.Ordinal));
        observe.Should().BeGreaterThan(first);
        recipe.Steps[observe].Should().Contain("then act_verified");
    }

    [Fact]
    public void The_instructions_show_how_to_act_and_see_in_one_call()
    {
        McpServerConfiguration.Instructions.Should()
            .Contain("To act and see in one call: run_steps [click, wait_visual_stable, screenshot].");
    }
}
