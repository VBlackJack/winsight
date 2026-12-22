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
using System.Globalization;
using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Modules.FileDialog;

/// <summary>Data of a successful <see cref="FileDialogSelector.Select"/>.</summary>
public sealed record FileDialogSelection(
    int ProcessId,
    string DialogTitle,
    long WindowHandle,
    string FilePath,
    bool Closed,
    long ElapsedMs,
    string Method);

/// <summary>A window of the target process, reported when a file dialog call fails.</summary>
public sealed record FileDialogWindow(long WindowHandle, string Title, string ClassName, string Kind);

/// <summary>Data of a failed <see cref="FileDialogSelector.Select"/>.</summary>
public sealed record FileDialogFailure(
    string Code,
    int ProcessId,
    string? DialogTitle = null,
    string? Step = null,
    string? CurrentValue = null,
    IReadOnlyList<FileDialogWindow>? Windows = null,
    bool Closed = false);

public sealed class FileDialogSelector : IDisposable
{
    public const string DialogNotFoundCode = "dialog_not_found";
    public const string FileNameNotAcceptedCode = "filename_not_accepted";
    public const string DialogStillOpenCode = "dialog_still_open";
    public const string ForegroundChangedCode = TextTyper.ForegroundChangedCode;
    public const string BackgroundMethod = "background";
    public const string FocusedMethod = "focused";
    public const string StandardDialogClass = "#32770";

    private const int ClosePollIntervalMs = 100;

    // A window passing by while the dialog closes is not a question: it must be seen twice.
    private const int RaisedWindowConfirmPolls = 2;

    private readonly IFileDialogDriver _driver;

    public FileDialogSelector(WindowDiscovery discovery)
        : this(new UiaFileDialogDriver(discovery))
    {
    }

    internal FileDialogSelector(IFileDialogDriver driver) => _driver = driver;

    public void Dispose() => (_driver as IDisposable)?.Dispose();

    public static WindowDescriptor? PickDialog(IReadOnlyList<WindowDescriptor> windows, string? dialogTitle)
    {
        ArgumentNullException.ThrowIfNull(windows);
        bool titled = !string.IsNullOrWhiteSpace(dialogTitle);
        List<WindowDescriptor> candidates = titled
            ? windows.Where(w => w.Title.Contains(dialogTitle!, StringComparison.OrdinalIgnoreCase)).ToList()
            : windows.ToList();

        // A title the caller gave may also match the application's own window.
        return candidates.FirstOrDefault(w => string.Equals(w.ClassName, StandardDialogClass, StringComparison.Ordinal))
            ?? candidates.FirstOrDefault(w => w.Kind == WindowClassifier.KindDialog || w.IsModal)
            ?? (titled ? candidates.FirstOrDefault() : null);
    }

    /// <summary>
    /// Enter <paramref name="filePath"/> in the process' open file dialog and
    /// confirm it: first through UI Automation patterns alone, then, only if
    /// that did not close the dialog, with the dialog in the foreground.
    /// </summary>
    public OperationResult Select(int processId, string filePath, string? dialogTitle, int timeoutMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        IReadOnlyList<WindowDescriptor> before = _driver.ListWindows(processId);
        WindowDescriptor? dialog = PickDialog(before, dialogTitle);
        if (dialog is null)
        {
            return OperationResult.FailureWith(
                "No open file dialog (#32770 or modal dialog) was found for the target process.",
                new FileDialogFailure(DialogNotFoundCode, processId));
        }

        Attempt attempt = new(
            processId, dialog, filePath, timeoutMs,
            before.Select(w => w.WindowHandle).ToHashSet(),
            Stopwatch.StartNew());

        if (TryBackground(attempt) is { } background)
        {
            return background;
        }
        return Focused(attempt);
    }

    /// <summary>The final result when no focus is needed or wanted, else null.</summary>
    private OperationResult? TryBackground(Attempt attempt)
    {
        long handle = attempt.Dialog.WindowHandle;
        IFileDialogControl? edit = _driver.FindFileNameEdit(handle);
        if (edit is null || !TrySetAndVerify(edit, attempt.FilePath))
        {
            return null;
        }
        if (_driver.FindConfirmButton(handle) is not { } button)
        {
            return null;
        }

        // An Invoke that reports a failure may still have confirmed the dialog.
        bool invoked = _driver.TryInvoke(button);
        if (invoked ? WaitUntilClosed(attempt) : !IsOpen(attempt))
        {
            return Selected(attempt, BackgroundMethod);
        }

        // An overwrite question or an error message is for the caller to answer:
        // typing the path again underneath it would help nobody.
        return RaisedWindow(attempt) ? StillOpen(attempt, "confirm") : null;
    }

    private OperationResult Focused(Attempt attempt)
    {
        long handle = attempt.Dialog.WindowHandle;
        if (!IsOpen(attempt))
        {
            return OperationResult.FailureWith(
                "The file dialog closed before the path could be confirmed.",
                new FileDialogFailure(DialogNotFoundCode, attempt.ProcessId, attempt.Dialog.Title));
        }
        if (_driver.CheckInputAllowed(attempt.ProcessId) is { } blocked)
        {
            return blocked;
        }

        using IDisposable lease = _driver.AcquireInput();
        if (_driver.Focus(attempt.ProcessId, handle) is { } focusError)
        {
            return Fail(attempt, ForegroundChangedCode, focusError, "focus");
        }
        if (_driver.FindFileNameEdit(handle) is not { } edit)
        {
            return Fail(
                attempt, FileNameNotAcceptedCode,
                "The dialog has no single File name input.", "type_path");
        }
        if (!TrySetAndVerify(edit, attempt.FilePath) && TypePath(attempt, edit) is { } notTyped)
        {
            return notTyped;
        }

        if (_driver.FindConfirmButton(handle) is not { } button ||
            !(_driver.TryInvoke(button) || !IsOpen(attempt) || _driver.TryClick(button, handle)))
        {
            return Fail(
                attempt, DialogStillOpenCode,
                "The path was entered but the Open/Save button could not be pressed.", "confirm");
        }
        return WaitUntilClosed(attempt) ? Selected(attempt, FocusedMethod) : StillOpen(attempt, "confirm");
    }

    private bool TrySetAndVerify(IFileDialogControl edit, string filePath) =>
        _driver.TrySetValue(edit, filePath) &&
        string.Equals(_driver.ReadValue(edit), filePath, StringComparison.Ordinal);

    /// <summary>Keyboard fallback. Null once the path is in the edit, else the failure.</summary>
    private OperationResult? TypePath(Attempt attempt, IFileDialogControl edit)
    {
        long handle = attempt.Dialog.WindowHandle;
        if (!_driver.FocusControl(edit))
        {
            return Fail(
                attempt, FileNameNotAcceptedCode,
                "The File name input did not take the keyboard focus, so nothing was typed.", "type_path");
        }
        if (!_driver.IsForeground(handle))
        {
            return Fail(
                attempt, ForegroundChangedCode,
                "The dialog lost the foreground before typing, so nothing was typed.", "type_path");
        }

        // Typing appends to a suggested name unless it is selected first.
        _driver.SelectAll();
        string? stopped = TextTyper.Send(
            TextTyper.Plan(attempt.FilePath), () => _driver.IsForeground(handle), _driver.SendStroke);
        if (stopped is not null)
        {
            return Fail(attempt, ForegroundChangedCode, stopped, "type_path");
        }

        string? value = _driver.ReadValue(edit);
        return value is null || string.Equals(value, attempt.FilePath, StringComparison.Ordinal)
            ? null
            : Fail(
                attempt, FileNameNotAcceptedCode,
                "The File name input does not hold the requested path.", "type_path");
    }

    private bool IsOpen(Attempt attempt) =>
        _driver.ListWindows(attempt.ProcessId).Any(w => w.WindowHandle == attempt.Dialog.WindowHandle);

    // False once the timeout is spent, or as soon as a question or an error message is on screen.
    private bool WaitUntilClosed(Attempt attempt)
    {
        Stopwatch wait = Stopwatch.StartNew();
        int raisedPolls = 0;
        while (IsOpen(attempt))
        {
            raisedPolls = RaisedWindow(attempt) ? raisedPolls + 1 : 0;
            if (raisedPolls >= RaisedWindowConfirmPolls || wait.ElapsedMilliseconds >= attempt.TimeoutMs)
            {
                return false;
            }
            Thread.Sleep(ClosePollIntervalMs);
        }
        return true;
    }

    // Autocomplete drop-downs and tooltips do not count: only a window that asks something.
    private bool RaisedWindow(Attempt attempt) =>
        _driver.ListWindows(attempt.ProcessId).Any(w =>
            !attempt.KnownWindows.Contains(w.WindowHandle) &&
            (w.IsModal || w.Kind == WindowClassifier.KindDialog || w.ClassName == StandardDialogClass));

    private static OperationResult Selected(Attempt attempt, string method) =>
        OperationResult.OkWith(new FileDialogSelection(
            attempt.ProcessId,
            attempt.Dialog.Title,
            attempt.Dialog.WindowHandle,
            attempt.FilePath,
            Closed: true,
            attempt.Elapsed.ElapsedMilliseconds,
            method));

    private OperationResult StillOpen(Attempt attempt, string step) =>
        Fail(
            attempt, DialogStillOpenCode,
            string.Create(
                CultureInfo.InvariantCulture,
                $"File dialog \"{attempt.Dialog.Title}\" remained open. " +
                $"Check 'windows' for an overwrite question or an invalid path message."),
            step);

    private OperationResult Fail(Attempt attempt, string code, string message, string step)
    {
        List<FileDialogWindow> windows = _driver.ListWindows(attempt.ProcessId)
            .Take(UiaDefaults.MaxReportedCandidates)
            .Select(w => new FileDialogWindow(w.WindowHandle, w.Title, w.ClassName, w.Kind))
            .ToList();
        string? value = IsOpen(attempt) && _driver.FindFileNameEdit(attempt.Dialog.WindowHandle) is { } edit
            ? _driver.ReadValue(edit)
            : null;
        return OperationResult.FailureWith(
            message,
            new FileDialogFailure(code, attempt.ProcessId, attempt.Dialog.Title, step, value, windows));
    }

    private sealed record Attempt(
        int ProcessId,
        WindowDescriptor Dialog,
        string FilePath,
        int TimeoutMs,
        HashSet<long> KnownWindows,
        Stopwatch Elapsed);
}
