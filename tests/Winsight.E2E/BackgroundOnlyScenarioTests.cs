/*
 * Copyright 2026 Julien Bombled
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text.Json;
using FlaUI.Core.Input;
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Winsight.Mcp;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.E2E;

/// <summary>
/// A background-only action on a real window while a person counts as active: the
/// yield threshold is so long that any input ever made in the session is recent.
/// </summary>
[Trait("Category", "E2E")]
public sealed class BackgroundOnlyScenarioTests : IDisposable
{
    private const string SampleTitle = "Winsight Sample - Counter";
    private const string ListId = "OptionSelector";
    private const string OtherItem = "Beta";
    private const string MissingItem = "Omega";

    private readonly List<Process> _processes = new();
    private readonly string? _yieldBefore = Environment.GetEnvironmentVariable(UserActivityPolicy.YieldToUserVariable);

    [Fact]
    public async Task Only_a_background_action_runs_while_a_person_is_active()
    {
        Process sample = StartSample();
        PersonIsActive();
        SceneStore store = new();
        SceneExpectation counted = new("name", "Count: 1", new ElementLocator(AutomationId: "CountLabel"));

        JsonElement refused = await Act(store, sample, "IncrementButton", "activate", counted, backgroundOnly: false);
        refused.GetProperty("status").GetString().Should().Be("blocked", refused.ToString());
        refused.GetProperty("message").GetString().Should().StartWith(UserActivityPolicy.UserActiveCode);

        JsonElement accepted = await Act(store, sample, "IncrementButton", "activate", counted, backgroundOnly: true);
        accepted.GetProperty("status").GetString().Should().Be("verified", accepted.ToString());
    }

    // Fresh windows for each action: once one has taken the foreground, the next ones could not be judged.
    [Theory]
    [InlineData("IncrementButton", "activate", "name", "Count: 1", "CountLabel", null)]
    [InlineData("FeatureToggle", "activate", "toggle", "On", "FeatureToggle", null)]
    [InlineData(ListId, "expand", "any_change", null, null, null)]
    [InlineData(ListId, "select_item", "selected_item", OtherItem, ListId, OtherItem)]
    public async Task Background_actions_leave_the_foreground_and_the_pointer_alone(
        string id, string action, string expectKind, string? expected, string? expectedOn, string? item)
    {
        Process sample = StartSample();
        Process person = StartSample();
        ElementState label = (ElementState)new ElementStateReader().Read(
            person.Id, new ElementLocator(AutomationId: "CountLabel")).Data!;
        OperationResult click = new ActionInvoker().ClickPoint(
            person.Id, label.X + label.Width / 2, label.Y + label.Height / 2, windowRelative: false, focusWindow: true);
        click.Success.Should().BeTrue(click.Error);
        IsForeground(person).Should().BeTrue();
        PersonIsActive();
        Point pointer = Mouse.Position;
        SceneExpectation expect = new(
            expectKind, expected, expectedOn is null ? null : new ElementLocator(AutomationId: expectedOn));

        JsonElement result = await Act(new SceneStore(), sample, id, action, expect, backgroundOnly: true, item);

        result.GetProperty("status").GetString().Should().Be("verified", result.ToString());
        IsForeground(person).Should().BeTrue($"{action} on {id} must not take the foreground");
        Mouse.Position.Should().Be(pointer);
    }

    // On a WPF window, the observation that precedes the action used to decide whether the focus moves.
    [Fact]
    public void A_background_action_keeps_the_keyboard_focus_that_an_ordinary_one_takes()
    {
        Process sample = StartSample();
        UiaSceneDriver driver = new();
        SceneElement Element(string id) => driver.Capture(sample.Id, SampleTitle, 200).Elements
            .Single(e => e.Locator.AutomationId == id);
        void Act(string id, string action, bool backgroundOnly)
        {
            SceneElement target = Element(id);
            OperationResult result = driver.Act(
                target,
                new SceneAction("o", target.Ref, action, new SceneExpectation("exists"), BackgroundOnly: backgroundOnly),
                [], () => { });
            result.Success.Should().BeTrue(result.Error);
        }

        Act("ResetButton", "focus", backgroundOnly: false);
        Element("ResetButton").Focused.Should().BeTrue();

        Act("IncrementButton", "activate", backgroundOnly: true);
        Act("FeatureToggle", "activate", backgroundOnly: true);
        Element("ResetButton").Focused.Should().BeTrue("a background action leaves the keyboard where it is");

        Act("IncrementButton", "activate", backgroundOnly: false);
        Element("IncrementButton").Focused.Should().BeTrue("an ordinary action focuses its target");
    }

    [Fact]
    public void A_missing_item_does_not_leave_the_list_open()
    {
        Process sample = StartSample();
        PersonIsActive();
        UiaSceneDriver driver = new();
        SceneElement List() => driver.Capture(sample.Id, SampleTitle, 200).Elements
            .Single(e => e.Locator.AutomationId == ListId);
        SceneElement list = List();

        OperationResult result = driver.Act(
            list,
            new SceneAction("o", list.Ref, "select_item", new SceneExpectation("exists"), ItemName: MissingItem, BackgroundOnly: true),
            [], () => { });

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(MissingItem).And.Contain(OtherItem);
        List().ExpandCollapseState.Should().Be("Collapsed");
    }

    private static void PersonIsActive()
    {
        Environment.SetEnvironmentVariable(
            UserActivityPolicy.YieldToUserVariable, int.MaxValue.ToString(CultureInfo.InvariantCulture));
        UserActivityPolicy.CheckYield().Should().NotBeNull("the scenario needs a person's input to have been seen");
    }

    private static bool IsForeground(Process process) =>
        new WindowDiscovery().List(process.Id).Any(window => window.IsForeground);

    private static async Task<JsonElement> Act(
        SceneStore store, Process process, string automationId, string action, SceneExpectation expect,
        bool backgroundOnly, string? item = null)
    {
        using JsonDocument observed = JsonDocument.Parse(
            VerifiedSceneTool.Observe(store, new SessionTarget(), process.Id, SampleTitle));
        string id = observed.RootElement.GetProperty("data").GetProperty("id").GetString()!;
        SceneElement target = store.Get(id)!.Capture.Elements.Single(e => e.Locator.AutomationId == automationId);
        using JsonDocument result = JsonDocument.Parse(await VerifiedSceneTool.Act(
            store,
            new SceneAction(id, target.Ref, action, expect, ItemName: item, BackgroundOnly: backgroundOnly),
            TestContext.Current.CancellationToken));
        return result.RootElement.Clone();
    }

    private Process StartSample() =>
        Start(
            new ProcessStartInfo(SampleAppLocator.ResolveExecutablePath()) { UseShellExecute = false },
            new ElementLocator(AutomationId: "CountLabel"));

    private Process Start(ProcessStartInfo start, ElementLocator ready)
    {
        Process process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start the fixture.");
        _processes.Add(process);
        OperationResult appeared = new ElementWaiter().Wait(
            process.Id, ready, WaitCondition.Exists, cancellationToken: TestContext.Current.CancellationToken);
        appeared.Success.Should().BeTrue(appeared.Error);
        return process;
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(UserActivityPolicy.YieldToUserVariable, _yieldBefore);
        foreach (Process process in _processes)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            process.Dispose();
        }
    }
}
