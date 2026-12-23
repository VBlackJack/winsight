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

using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.E2E;

/// <summary>Windows nested under another window's UI Automation root: an MDI child and an owned dialog.</summary>
[Trait("Category", "E2E")]
public class NestedWindowScenarioTests
{
    private const string FrameTitle = "Winsight Lab - MDI";
    private const string ChildButtonId = "MdiChildButton";
    private const string DisabledButtonId = "MdiDisabledButton";
    private const string DialogButtonId = "MdiDialogButton";
    private const string LongTextId = "MdiLongText";
    private const string ClickStateId = "MdiClickState";
    private const int CaptureLimit = 500;
    private const int LongTextLength = 600;
    private const int CutLength = 512;

    [Fact]
    public void A_button_in_an_mdi_child_is_observed_read_and_clicked()
    {
        using WpfLabSession lab = Start();
        UiaSceneDriver driver = new();

        SceneElement button = Observe(driver, lab, ChildButtonId);
        OperationResult state = new ElementStateReader().Read(
            lab.ProcessId, new ElementLocator(AutomationId: ChildButtonId), FrameTitle);
        OperationResult clicked = Activate(driver, button);

        state.Success.Should().BeTrue(state.Error);
        clicked.Success.Should().BeTrue(clicked.Error);
        lab.WaitForName(ClickStateId, "clicked").Should().BeTrue();
        driver.ReadPinned(lab.ProcessId, button)!.AutomationId.Should().Be(ChildButtonId);
    }

    [Fact]
    public void A_matching_search_returns_an_element_that_can_be_acted_on()
    {
        using WpfLabSession lab = Start();
        UiaSceneDriver driver = new();

        SceneCapture capture = driver.CaptureMatching(
            lab.ProcessId, FrameTitle, new ElementLocator(AutomationId: ChildButtonId));
        OperationResult clicked = Activate(driver, capture.Elements.Should().ContainSingle().Which);

        clicked.Success.Should().BeTrue(clicked.Error);
        lab.WaitForName(ClickStateId, "clicked").Should().BeTrue();
    }

    [Fact]
    public void A_button_of_an_owned_dialog_appears_once()
    {
        using WpfLabSession lab = Start();

        SceneCapture capture = new UiaSceneDriver().Capture(lab.ProcessId, null, CaptureLimit);

        capture.Elements.Where(e => e.Locator.AutomationId == DialogButtonId).Should().ContainSingle();
    }

    [Fact]
    public void A_disabled_button_is_refused_as_disabled()
    {
        using WpfLabSession lab = Start();
        UiaSceneDriver driver = new();

        OperationResult result = Activate(driver, Observe(driver, lab, DisabledButtonId));

        result.Success.Should().BeFalse();
        result.Error.Should().Be("stale: target is disabled.");
        result.Data!.ToString().Should().Contain(UiaSceneDriver.TargetDisabledCode);
    }

    [Fact]
    public void A_cut_text_reports_its_length_and_is_read_back_whole()
    {
        using WpfLabSession lab = Start();
        UiaSceneDriver driver = new();

        SceneElement box = Observe(driver, lab, LongTextId);

        box.Value.Should().HaveLength(CutLength);
        box.ValueLength.Should().Be(LongTextLength);
        driver.ReadPinned(lab.ProcessId, box)!.Value.Should().HaveLength(LongTextLength);
    }

    private static SceneElement Observe(UiaSceneDriver driver, WpfLabSession lab, string id) =>
        driver.Capture(lab.ProcessId, FrameTitle, CaptureLimit).Elements.Single(e => e.Locator.AutomationId == id);

    private static OperationResult Activate(UiaSceneDriver driver, SceneElement target) => driver.Act(
        target, new SceneAction("o", target.Ref, "activate", new SceneExpectation("exists")), [], () => { });

    private static WpfLabSession Start()
    {
        WpfLabSession lab = WpfLabSession.Start("--mdi");
        // The dialog opens last, after the main window has rendered.
        OperationResult opened = new ElementWaiter().Wait(
            lab.ProcessId, new ElementLocator(AutomationId: DialogButtonId), WaitCondition.Exists);
        if (!opened.Success)
        {
            lab.Dispose();
        }
        opened.Success.Should().BeTrue(opened.Error);
        return lab;
    }
}
