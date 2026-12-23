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
/// click_element, type_text and select_item with backgroundOnly, on a real window,
/// while another one is in front and a person counts as active.
/// </summary>
[Trait("Category", "E2E")]
public sealed class BackgroundPrimitiveScenarioTests : IDisposable
{
    private const string ProbeClassName = "WinsightPointerProbe";
    private const string PressCountId = "ProbePressCount";

    private readonly List<Process> _processes = new();
    private readonly string? _yieldBefore = Environment.GetEnvironmentVariable(UserActivityPolicy.YieldToUserVariable);

    [Fact]
    public void A_background_click_leaves_the_foreground_and_the_pointer_alone()
    {
        Process sample = StartSample();
        Process person = StartSample();
        Point pointer = PutThePersonInFront(person);

        JsonElement result = Parse(InvokeActionTool.ClickElement(
            new ActionInvoker(), new SessionTarget(), automationId: "IncrementButton", processId: sample.Id,
            backgroundOnly: true));

        Succeeded(result);
        Wait(sample, new ElementLocator(AutomationId: "CountLabel", Name: "Count: 1"));
        Untouched(person, pointer);
    }

    [Fact]
    public void A_background_type_leaves_the_foreground_and_the_pointer_alone()
    {
        Process sample = StartSample();
        // The dialog is opened before the person takes the foreground: a new window may claim it.
        OperationResult opened = new ActionInvoker().Click(sample.Id, new ElementLocator(AutomationId: "OpenDialogButton"));
        opened.Success.Should().BeTrue(opened.Error);
        ElementLocator input = new(AutomationId: "NoteInput");
        Wait(sample, input);
        Process person = StartSample();
        Point pointer = PutThePersonInFront(person);

        JsonElement result = Parse(InvokeActionTool.TypeText(
            new ActionInvoker(), new SessionTarget(), "typed in the background", automationId: "NoteInput",
            processId: sample.Id, backgroundOnly: true));

        Succeeded(result);
        ElementState state = (ElementState)new ElementStateReader().Read(sample.Id, input).Data!;
        state.Value.Should().Be("typed in the background");
        Untouched(person, pointer);
    }

    [Fact]
    public void A_background_selection_leaves_the_foreground_and_the_pointer_alone()
    {
        Process sample = StartSample();
        Process person = StartSample();
        Point pointer = PutThePersonInFront(person);

        JsonElement result = Parse(InvokeActionTool.SelectItem(
            new ActionInvoker(), new SessionTarget(), itemName: "Beta", automationId: "OptionSelector",
            processId: sample.Id, backgroundOnly: true));

        Succeeded(result);
        result.GetProperty("data").GetProperty("selectedName").GetString().Should().Be("Beta");
        Untouched(person, pointer);
    }

    // A surface drawn by the application exposes no pattern: nothing may reach it.
    [Fact]
    public void A_drawn_surface_without_pattern_is_refused()
    {
        using WpfLabSession lab = PointerProbeScenarioTests.StartWithProbe();

        JsonElement result = Parse(InvokeActionTool.ClickElement(
            new ActionInvoker(), new SessionTarget(), className: ProbeClassName, processId: lab.ProcessId,
            backgroundOnly: true));

        result.GetProperty("success").GetBoolean().Should().BeFalse();
        result.GetProperty("data").GetProperty("code").GetString().Should()
            .Be(ActionInvoker.BackgroundUnsupportedCode, result.ToString());
        lab.ReadName(PressCountId).Should().Be("0");
    }

    private static Point PutThePersonInFront(Process person)
    {
        ElementState label = (ElementState)new ElementStateReader().Read(
            person.Id, new ElementLocator(AutomationId: "CountLabel")).Data!;
        OperationResult click = new ActionInvoker().ClickPoint(
            person.Id, label.X + label.Width / 2, label.Y + label.Height / 2, windowRelative: false, focusWindow: true);
        click.Success.Should().BeTrue(click.Error);
        IsForeground(person).Should().BeTrue();
        Environment.SetEnvironmentVariable(
            UserActivityPolicy.YieldToUserVariable, int.MaxValue.ToString(CultureInfo.InvariantCulture));
        UserActivityPolicy.CheckYield().Should().NotBeNull("the scenario needs a person's input to have been seen");
        return Mouse.Position;
    }

    private static void Untouched(Process person, Point pointer)
    {
        IsForeground(person).Should().BeTrue("a background action must not take the foreground");
        Mouse.Position.Should().Be(pointer);
    }

    private static bool IsForeground(Process process) =>
        new WindowDiscovery().List(process.Id).Any(window => window.IsForeground);

    private static JsonElement Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void Succeeded(JsonElement result)
    {
        result.GetProperty("success").GetBoolean().Should().BeTrue(result.ToString());
        result.GetProperty("data").GetProperty("background").GetBoolean().Should().BeTrue();
    }

    private static void Wait(Process process, ElementLocator locator)
    {
        OperationResult appeared = new ElementWaiter().Wait(
            process.Id, locator, WaitCondition.Exists, cancellationToken: TestContext.Current.CancellationToken);
        appeared.Success.Should().BeTrue(appeared.Error);
    }

    private Process StartSample()
    {
        Process process = Process.Start(
                new ProcessStartInfo(SampleAppLocator.ResolveExecutablePath()) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Failed to start the fixture.");
        _processes.Add(process);
        Wait(process, new ElementLocator(AutomationId: "CountLabel"));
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
