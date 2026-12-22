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
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.FileDialog;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.E2E;

[Trait("Category", "E2E")]
public class FileDialogScenarioTests(ITestOutputHelper output)
{
    private const string FileDialogArgumentPrefix = "--file-dialog=";
    private const string ChosenPathLabelId = "ChosenPathLabel";
    private const string CancelButtonName = "Cancel";
    private const string DismissButtonName = "OK";
    private const string ExistingContent = "do not overwrite";
    private const int CloseTimeoutMs = 10_000;

    [Fact]
    public void Existing_file_is_opened() => Run("open", (pid, folder) =>
    {
        string path = CreateFile(folder, "existing.txt");

        AssertSelected(Select(pid, path));

        AssertChosen(pid, folder, "existing.txt");
    });

    [Fact]
    public void New_name_is_saved() => Run("save", (pid, folder) =>
    {
        AssertSelected(Select(pid, Path.Combine(folder, "new.txt")));

        AssertChosen(pid, folder, "new.txt");
    });

    [Fact]
    public void Overwrite_question_is_reported_and_left_unanswered() => Run("save", (pid, folder) =>
    {
        string path = CreateFile(folder, "existing.txt");

        OperationResult result = Select(pid, path);

        // The question may carry the dialog's own title: it is told apart as a second
        // standard dialog window.
        FileDialogFailure failure = AssertStillOpen(result);
        failure.Windows.Should().Contain(w =>
            w.ClassName == FileDialogSelector.StandardDialogClass && w.WindowHandle != failure.WindowHandle);
        File.ReadAllText(path).Should().Be(ExistingContent);

        // While it waits for an answer, the disabled dialog is left alone.
        OperationResult blocked = Select(pid, Path.Combine(folder, "other.txt"));
        AssertFailure(blocked, FileDialogSelector.DialogBlockedCode);
        File.ReadAllText(path).Should().Be(ExistingContent);
    });

    [Fact]
    public void Folder_is_picked() => Run("folder", (pid, folder) =>
    {
        string picked = Directory.CreateDirectory(Path.Combine(folder, "picked")).FullName;

        AssertSelected(Select(pid, picked));

        AssertChosen(pid, folder, "picked");
    });

    [Fact]
    public void Missing_file_fails_and_leaves_the_dialog_usable() => Run("open", (pid, folder) =>
    {
        OperationResult result = Select(pid, Path.Combine(folder, "missing.txt"));

        AssertStillOpen(result);
        OperationResult dismissed = new ActionInvoker().Click(
            pid, new ElementLocator(Name: DismissButtonName, ControlType: "Button"));
        dismissed.Success.Should().BeTrue(dismissed.Error);

        string path = CreateFile(folder, "existing.txt");
        AssertSelected(Select(pid, path));
        AssertChosen(pid, folder, "existing.txt");
    });

    private static void Run(string kind, Action<int, string> scenario)
    {
        string executablePath = SampleAppLocator.ResolveExecutablePath();
        File.Exists(executablePath).Should().BeTrue(
            $"the sample app must be built before running E2E tests (looked at: {executablePath})");
        string folder = Directory.CreateTempSubdirectory("winsight-dialog-").FullName;
        try
        {
            ProcessStartInfo start = new(executablePath) { UseShellExecute = false };
            start.ArgumentList.Add(FileDialogArgumentPrefix + kind);
            using Process process = Process.Start(start)
                ?? throw new InvalidOperationException("Failed to start sample app.");
            try
            {
                OperationResult appeared = new ElementWaiter().Wait(
                    process.Id,
                    new ElementLocator(Name: CancelButtonName, ControlType: "Button"),
                    WaitCondition.Exists);
                appeared.Success.Should().BeTrue(appeared.Error);

                scenario(process.Id, folder);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static OperationResult Select(int processId, string path)
    {
        using FileDialogSelector selector = new(new WindowDiscovery());
        return selector.Select(processId, path, dialogTitle: null, CloseTimeoutMs);
    }

    private static string CreateFile(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, ExistingContent);
        return path;
    }

    private void AssertSelected(OperationResult result)
    {
        result.Success.Should().BeTrue(result.Error);
        FileDialogSelection selection = result.Data.Should().BeOfType<FileDialogSelection>().Subject;
        selection.Closed.Should().BeTrue();
        selection.Method.Should().BeOneOf(FileDialogSelector.BackgroundMethod, FileDialogSelector.FocusedMethod);
        output.WriteLine($"select_file_dialog method: {selection.Method}");
    }

    private static FileDialogFailure AssertStillOpen(OperationResult result) =>
        AssertFailure(result, FileDialogSelector.DialogStillOpenCode);

    private static FileDialogFailure AssertFailure(OperationResult result, string code)
    {
        result.Success.Should().BeFalse();
        FileDialogFailure failure = result.Data.Should().BeOfType<FileDialogFailure>().Subject;
        failure.Code.Should().Be(code, result.Error);
        return failure;
    }

    // The dialog may return a long path where the temp folder was given in short form:
    // only the part below it is compared.
    private static void AssertChosen(int processId, string folder, string name)
    {
        OperationResult shown = new ElementWaiter().Wait(
            processId,
            new ElementLocator(
                AutomationId: ChosenPathLabelId,
                NameContains: Path.Combine(Path.GetFileName(folder), name)),
            WaitCondition.Exists);
        shown.Success.Should().BeTrue(shown.Error);
    }
}
