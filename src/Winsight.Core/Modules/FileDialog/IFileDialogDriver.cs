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

using Winsight.Core.Models;
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Core.Modules.FileDialog;

/// <summary>A control of a file dialog, as the driver that found it knows it.</summary>
internal interface IFileDialogControl;

/// <summary>
/// Desktop operations of <see cref="FileDialogSelector"/>. Every lookup is
/// scoped to one window handle, never to a title, which another window may share.
/// Only <see cref="SelectAll"/>, <see cref="SendStroke"/> and <see cref="TryClick"/>
/// send physical input; <see cref="Focus"/> and <see cref="FocusControl"/> move focus, and so do
/// <see cref="TrySetValue"/> and <see cref="TryInvoke"/> when asked to take it.
/// </summary>
internal interface IFileDialogDriver
{
    IReadOnlyList<WindowDescriptor> ListWindows(int processId);

    /// <summary>Whether the window holds a file name input, enabled or not.</summary>
    bool HasFileNameEdit(long windowHandle);

    /// <summary>False while a modal box in front of the window has disabled it.</summary>
    bool IsEnabled(long windowHandle);

    /// <summary>The single enabled file name input of the window, or null.</summary>
    IFileDialogControl? FindFileNameEdit(long windowHandle);

    IFileDialogControl? FindConfirmButton(long windowHandle);

    bool TrySetValue(IFileDialogControl control, string value, bool takeFocus);

    string? ReadValue(IFileDialogControl control);

    bool TryInvoke(IFileDialogControl control, bool takeFocus);

    /// <summary>Why input cannot reach the process (for instance it runs elevated), or null.</summary>
    OperationResult? CheckInputAllowed(int processId);

    IDisposable AcquireInput();

    /// <summary>Bring the window to the foreground; null on success, else why it failed.</summary>
    OperationResult? Focus(int processId, long windowHandle);

    bool IsForeground(long windowHandle);

    bool FocusControl(IFileDialogControl control);

    void SelectAll();

    void SendStroke(TextStroke stroke);

    /// <summary>Click the control, refusing if the window is no longer the foreground.</summary>
    bool TryClick(IFileDialogControl control, long windowHandle);
}
