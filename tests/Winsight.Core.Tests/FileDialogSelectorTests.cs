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
using Winsight.Core.Modules.FileDialog;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

public class FileDialogSelectorTests
{
    private const int Pid = 42;
    private const long Main = 10;
    private const long Dialog = 20;
    private const long Prompt = 30;
    private const int TimeoutMs = 30;
    private const int LongTimeoutMs = 1500;
    private const string FilePath = @"C:\data\report.txt";

    [Fact]
    public void Standard_dialog_wins_over_another_window_with_the_requested_title()
    {
        WindowDescriptor main = new(Pid, Main, "Open project", "app", false, 0, 0, 800, 600, WindowClassifier.KindMain, "AppFrame");
        WindowDescriptor dialog = Window(Dialog, "Open");

        FileDialogSelector.PickDialog([main, dialog], "Open")!.WindowHandle.Should().Be(Dialog);
    }

    [Fact]
    public void Background_route_sets_verifies_and_invokes_without_any_focus_or_input()
    {
        FakeDriver driver = new();

        OperationResult result = Select(driver);

        result.Success.Should().BeTrue(result.Error);
        FileDialogSelection data = result.Data.Should().BeOfType<FileDialogSelection>().Subject;
        data.Method.Should().Be(FileDialogSelector.BackgroundMethod);
        data.WindowHandle.Should().Be(Dialog);
        driver.Calls.Should().Equal("set", "invoke");
        driver.CallsTakingFocus.Should().BeEmpty();
    }

    [Fact]
    public void Focused_route_gives_the_focus_to_the_controls_it_uses()
    {
        FakeDriver driver = new() { InvokeFailures = 1 };

        Select(driver).Success.Should().BeTrue();

        driver.Calls.Should().Equal("set", "invoke", "focus", "set", "invoke");
        driver.CallsTakingFocus.Should().Equal("set", "invoke");
    }

    [Fact]
    public void Value_read_back_differently_is_never_confirmed_in_background()
    {
        FakeDriver driver = new() { ValueSetFails = true };

        OperationResult result = Select(driver);

        result.Success.Should().BeTrue(result.Error);
        ((FileDialogSelection)result.Data!).Method.Should().Be(FileDialogSelector.FocusedMethod);
        driver.Calls.Take(2).Should().Equal("set", "focus");
        driver.Typed.Should().Be(FilePath);
        driver.Calls.Should().ContainInOrder("focusControl", "selectAll", "invoke");
    }

    [Fact]
    public void Failed_invoke_falls_back_to_the_focused_route()
    {
        FakeDriver driver = new() { InvokeFailures = 1 };

        OperationResult result = Select(driver);

        ((FileDialogSelection)result.Data!).Method.Should().Be(FileDialogSelector.FocusedMethod);
        driver.Calls.Should().ContainInOrder("invoke", "focus", "set", "invoke");
        driver.Typed.Should().BeEmpty();
    }

    [Fact]
    public void Dialog_left_open_after_invoke_is_retried_focused_then_reported_with_the_current_value()
    {
        FakeDriver driver = new() { InvokeCloses = false, ClickCloses = false };

        OperationResult result = Select(driver);

        FileDialogFailure failure = Failure(result, FileDialogSelector.DialogStillOpenCode);
        failure.CurrentValue.Should().Be(FilePath);
        failure.Windows!.Select(w => w.WindowHandle).Should().BeEquivalentTo([Dialog, Main]);
        driver.Calls.Should().Contain("focus");
        result.Error.Should().NotContain(FilePath);
    }

    [Fact]
    public void Prompt_raised_by_the_confirm_is_reported_and_left_alone()
    {
        FakeDriver driver = new() { InvokeCloses = false, PromptOnInvoke = true };

        OperationResult result = Select(driver);

        FileDialogFailure failure = Failure(result, FileDialogSelector.DialogStillOpenCode);
        failure.Windows!.Select(w => w.Title).Should().Contain("Confirm Save As");
        driver.Calls.Should().Equal("set", "invoke");
    }

    [Fact]
    public void Prompt_on_screen_ends_the_wait_without_spending_the_timeout()
    {
        FakeDriver driver = new() { InvokeCloses = false, PromptOnInvoke = true };

        OperationResult result = new FileDialogSelector(driver).Select(Pid, FilePath, dialogTitle: null, LongTimeoutMs);

        Failure(result, FileDialogSelector.DialogStillOpenCode);
        // Two polls of the wait, then the failure report: far fewer than a full timeout.
        driver.Listings.Should().BeLessThan(10);
    }

    [Fact]
    public void Window_seen_on_a_single_poll_does_not_end_the_wait()
    {
        FakeDriver driver = new() { InvokeCloses = false, TransientWindowListings = 2 };

        OperationResult result = new FileDialogSelector(driver).Select(Pid, FilePath, dialogTitle: null, LongTimeoutMs);

        result.Success.Should().BeTrue(result.Error);
        ((FileDialogSelection)result.Data!).Method.Should().Be(FileDialogSelector.BackgroundMethod);
    }

    [Fact]
    public void Foreground_lost_before_typing_refuses_and_types_nothing()
    {
        FakeDriver driver = new() { ValueSetFails = true, ForegroundChecksBeforeLoss = 0 };

        OperationResult result = Select(driver);

        Failure(result, FileDialogSelector.ForegroundChangedCode);
        driver.Typed.Should().BeEmpty();
        driver.Calls.Should().NotContain(["selectAll", "invoke", "click"]);
    }

    [Fact]
    public void Foreground_lost_while_typing_stops_without_confirming()
    {
        FakeDriver driver = new() { ValueSetFails = true, ForegroundChecksBeforeLoss = 3 };

        OperationResult result = Select(driver);

        Failure(result, FileDialogSelector.ForegroundChangedCode);
        driver.Typed.Length.Should().BeLessThan(FilePath.Length);
        driver.Calls.Should().NotContain(["invoke", "click"]);
    }

    [Fact]
    public void Refused_focus_sends_nothing()
    {
        FakeDriver driver = new() { ValueSetFails = true, FocusError = "Focus did not move." };

        OperationResult result = Select(driver);

        Failure(result, FileDialogSelector.ForegroundChangedCode);
        driver.Typed.Should().BeEmpty();
    }

    [Fact]
    public void A_person_returning_while_the_dialog_is_focused_keeps_its_code_and_data()
    {
        OperationResult refusal = OperationResult.FailureWith("user_active: typing", new { code = "user_active" });
        FakeDriver driver = new() { ValueSetFails = true, FocusRefusal = refusal };

        OperationResult result = Select(driver);

        result.Should().BeSameAs(refusal);
        driver.Typed.Should().BeEmpty();
    }

    [Fact]
    public void Edit_that_does_not_take_keyboard_focus_receives_no_keystroke()
    {
        FakeDriver driver = new() { ValueSetFails = true, ControlFocusFails = true };

        OperationResult result = Select(driver);

        Failure(result, FileDialogSelector.FileNameNotAcceptedCode);
        driver.Typed.Should().BeEmpty();
    }

    [Fact]
    public void Missing_file_name_edit_is_filename_not_accepted()
    {
        FakeDriver driver = new() { HasEdit = false };

        OperationResult result = Select(driver);

        Failure(result, FileDialogSelector.FileNameNotAcceptedCode);
        driver.Calls.Should().NotContain("invoke");
    }

    [Fact]
    public void Message_box_listed_first_is_not_taken_for_the_file_dialog()
    {
        FakeDriver driver = new() { MessageBoxListings = int.MaxValue };

        OperationResult result = Select(driver);

        result.Success.Should().BeTrue(result.Error);
        ((FileDialogSelection)result.Data!).WindowHandle.Should().Be(Dialog);
    }

    [Fact]
    public void Message_box_closing_between_the_listing_and_the_lookup_is_waited_out()
    {
        FakeDriver driver = new() { MessageBoxListings = 1, DisabledChecks = 2 };

        OperationResult result = Select(driver);

        result.Success.Should().BeTrue(result.Error);
        ((FileDialogSelection)result.Data!).WindowHandle.Should().Be(Dialog);
        driver.Calls.Should().Equal("set", "invoke");
    }

    [Fact]
    public void Dialog_disabled_by_an_open_question_fails_at_once_and_is_not_written_to()
    {
        FakeDriver driver = new() { MessageBoxListings = int.MaxValue, DisabledChecks = int.MaxValue };

        OperationResult result = new FileDialogSelector(driver).Select(Pid, FilePath, dialogTitle: null, LongTimeoutMs);

        FileDialogFailure failure = Failure(result, FileDialogSelector.DialogBlockedCode);
        failure.WindowHandle.Should().Be(Dialog);
        failure.Windows!.Select(w => w.WindowHandle).Should().Contain([Prompt, Dialog]);
        driver.Calls.Should().BeEmpty();
    }

    [Fact]
    public void No_dialog_is_dialog_not_found()
    {
        FakeDriver driver = new() { DialogOpen = false };

        Failure(Select(driver), FileDialogSelector.DialogNotFoundCode);
        driver.Calls.Should().BeEmpty();
    }

    private static OperationResult Select(FakeDriver driver) =>
        new FileDialogSelector(driver).Select(Pid, FilePath, dialogTitle: null, TimeoutMs);

    private static FileDialogFailure Failure(OperationResult result, string code)
    {
        result.Success.Should().BeFalse();
        FileDialogFailure failure = result.Data.Should().BeOfType<FileDialogFailure>().Subject;
        failure.Code.Should().Be(code);
        return failure;
    }

    private static WindowDescriptor Window(long handle, string title) =>
        new(Pid, handle, title, "app", false, 0, 0, 500, 400, WindowClassifier.KindDialog,
            FileDialogSelector.StandardDialogClass, OwnerHandle: Main, IsModal: true);

    private sealed class Control : IFileDialogControl;

    private sealed class FakeDriver : IFileDialogDriver
    {
        private bool _promptOpen;
        private int _foregroundChecks;
        private int _transientListings;
        private int _disabledSeen;
        private string _value = string.Empty;

        public bool DialogOpen { get; set; } = true;
        public bool HasEdit { get; init; } = true;
        public bool ValueSetFails { get; init; }
        public int InvokeFailures { get; set; }
        public bool InvokeCloses { get; init; } = true;
        public bool ClickCloses { get; init; } = true;
        public bool PromptOnInvoke { get; init; }
        public int TransientWindowListings { get; init; }
        public int Listings { get; private set; }
        public int MessageBoxListings { get; init; }
        public int DisabledChecks { get; init; }
        public string? FocusError { get; init; }
        public OperationResult? FocusRefusal { get; init; }
        public bool ControlFocusFails { get; init; }
        public int ForegroundChecksBeforeLoss { get; init; } = int.MaxValue;
        public List<string> Calls { get; } = [];
        public List<string> CallsTakingFocus { get; } = [];
        public string Typed { get; private set; } = string.Empty;

        public IReadOnlyList<WindowDescriptor> ListWindows(int processId)
        {
            Listings++;
            List<WindowDescriptor> windows = [];
            if (_transientListings > 0)
            {
                windows.Add(Window(Prompt, "Closing"));
                // The dialog goes away right after the passing window does.
                if (--_transientListings == 0)
                {
                    windows.Add(Window(Dialog, "Save As"));
                    DialogOpen = false;
                    return windows;
                }
            }
            if (Listings <= MessageBoxListings) windows.Add(Window(Prompt, "Save As"));
            if (_promptOpen) windows.Add(Window(Prompt, "Confirm Save As"));
            if (DialogOpen) windows.Add(Window(Dialog, "Save As"));
            windows.Add(new(Pid, Main, "app", "app", false, 0, 0, 800, 600, WindowClassifier.KindMain, "AppFrame"));
            return windows;
        }

        public bool HasFileNameEdit(long windowHandle) => HasEdit && windowHandle == Dialog;

        public bool IsEnabled(long windowHandle) => windowHandle != Dialog || _disabledSeen++ >= DisabledChecks;

        public IFileDialogControl? FindFileNameEdit(long windowHandle) =>
            HasFileNameEdit(windowHandle) ? new Control() : null;

        public IFileDialogControl? FindConfirmButton(long windowHandle) => new Control();

        public bool TrySetValue(IFileDialogControl control, string value, bool takeFocus)
        {
            Calls.Add("set");
            if (takeFocus) CallsTakingFocus.Add("set");
            if (!ValueSetFails) _value = value;
            return true;
        }

        public string? ReadValue(IFileDialogControl control) => _value;

        public bool TryInvoke(IFileDialogControl control, bool takeFocus)
        {
            Calls.Add("invoke");
            if (takeFocus) CallsTakingFocus.Add("invoke");
            if (InvokeFailures-- > 0) return false;
            _promptOpen = PromptOnInvoke;
            _transientListings = TransientWindowListings;
            DialogOpen = !InvokeCloses;
            return true;
        }

        public OperationResult? CheckInputAllowed(int processId) => null;

        public IDisposable AcquireInput() => new MemoryStream();

        public OperationResult? Focus(int processId, long windowHandle)
        {
            Calls.Add("focus");
            return FocusRefusal ?? (FocusError is null ? null : OperationResult.Failure(FocusError));
        }

        public bool IsForeground(long windowHandle) => _foregroundChecks++ < ForegroundChecksBeforeLoss;

        public bool FocusControl(IFileDialogControl control)
        {
            Calls.Add("focusControl");
            return !ControlFocusFails;
        }

        public void SelectAll()
        {
            Calls.Add("selectAll");
            _value = string.Empty;
        }

        public void SendStroke(TextStroke stroke)
        {
            Typed += stroke.Unit;
            _value += stroke.Unit;
        }

        public bool TryClick(IFileDialogControl control, long windowHandle)
        {
            Calls.Add("click");
            DialogOpen = !ClickCloses;
            return true;
        }
    }
}
