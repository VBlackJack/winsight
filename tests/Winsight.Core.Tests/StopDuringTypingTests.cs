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
using Winsight.Core.Modules.Cdp;
using Winsight.Core.Modules.FileDialog;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Core.Modules.UserActivity;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>The stop switch set while a text is being typed, on the paths other than type_text.</summary>
public sealed class StopDuringTypingTests : IDisposable
{
    private const string Prefix = "stopped_by_user:";

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "winsight-tests", Guid.NewGuid().ToString("N"));
    private readonly StopSignal _signal;

    public StopDuringTypingTests()
    {
        _signal = new StopSignal(Path.Combine(_directory, "stop"));
        StopSignal.Replace(_signal);
    }

    public void Dispose()
    {
        StopSignal.Replace(null);
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Webview_typing_stops_at_the_next_stroke_and_releases_the_key_in_flight()
    {
        int keyDowns = 0;
        await using FakeCdpEndpoint endpoint = FakeCdpEndpoint.Start(command =>
        {
            if (command.Contains("keyDown", StringComparison.Ordinal) && ++keyDowns == 2)
            {
                _signal.Set();
            }
        });
        await using (CdpClient client = await endpoint.ConnectAsync())
        {
            Func<Task> act = () => client.TypeTextAsync("abcd", cancellationToken: TestContext.Current.CancellationToken);

            (await act.Should().ThrowAsync<InvalidOperationException>())
                .Which.Message.Should().StartWith(Prefix).And.Contain("after 4 of 8 key events");
        }

        (await endpoint.ReceivedAsync()).Should().Equal(
            "Input.dispatchKeyEvent keyDown a",
            "Input.dispatchKeyEvent keyUp ",
            "Input.dispatchKeyEvent keyDown b",
            "Input.dispatchKeyEvent keyUp ");
    }

    [Fact]
    public void A_stop_while_a_dialog_path_is_typed_carries_its_own_code_and_confirms_nothing()
    {
        StoppingDialog driver = new(_signal);

        OperationResult result = new FileDialogSelector(driver).Select(
            StoppingDialog.Pid, @"C:\data\report.txt", dialogTitle: null, timeoutMs: 30);

        result.Error.Should().StartWith(Prefix);
        FileDialogFailure failure = result.Data.Should().BeOfType<FileDialogFailure>().Subject;
        failure.Code.Should().Be("stopped_by_user");
        failure.Retryable.Should().BeFalse();
        driver.Strokes.Should().Be(1);
        driver.Confirmed.Should().BeFalse();
    }

    [Theory]
    [InlineData("stopped_by_user: stopped.", "stopped_by_user", false)]
    [InlineData("foreground_changed: lost.", null, null)]
    public void Type_keys_names_the_stop_in_its_data(string error, string? code, bool? retryable)
    {
        TypeKeysResult sent = new("keys", 4, 1, "App", null);

        OperationResult result = ActionInvoker.TypingFailed(error, sent);

        TypeKeysResult data = result.Data.Should().BeOfType<TypeKeysResult>().Subject;
        data.Code.Should().Be(code);
        data.Retryable.Should().Be(retryable);
    }

    private sealed class Control : IFileDialogControl;

    private sealed class StoppingDialog(StopSignal signal) : IFileDialogDriver
    {
        public const int Pid = 42;
        private const long Dialog = 20;

        public int Strokes { get; private set; }

        public bool Confirmed { get; private set; }

        public IReadOnlyList<WindowDescriptor> ListWindows(int processId) =>
            [new WindowDescriptor(Pid, Dialog, "Save As", "app", false, 0, 0, 500, 400,
                WindowClassifier.KindDialog, FileDialogSelector.StandardDialogClass, IsModal: true)];

        public bool HasFileNameEdit(long windowHandle) => true;

        public bool IsEnabled(long windowHandle) => true;

        public IFileDialogControl? FindFileNameEdit(long windowHandle) => new Control();

        public IFileDialogControl? FindConfirmButton(long windowHandle) => new Control();

        public bool TrySetValue(IFileDialogControl control, string value, bool takeFocus) => false;

        public string? ReadValue(IFileDialogControl control) => string.Empty;

        public bool TryInvoke(IFileDialogControl control, bool takeFocus) => Confirmed = true;

        public bool TryClick(IFileDialogControl control, long windowHandle) => Confirmed = true;

        public OperationResult? CheckInputAllowed(int processId) => null;

        public IDisposable AcquireInput() => new MemoryStream();

        public OperationResult? Focus(int processId, long windowHandle) => null;

        public bool IsForeground(long windowHandle) => true;

        public bool FocusControl(IFileDialogControl control) => true;

        public void SelectAll()
        {
        }

        public void SendStroke(TextStroke stroke)
        {
            Strokes++;
            signal.Set();
        }
    }
}
