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

namespace Winsight.Core.Modules.Clipboard;

/// <summary>The clipboard operations a paste is made of; replaced by a recorder in tests.</summary>
internal interface IPasteClipboard
{
    ClipboardSnapshot Capture();

    /// <summary>
    /// Replace the clipboard with <paramref name="text"/>.
    /// <paramref name="mayHaveEmptied"/> is false only when the clipboard is
    /// certainly as it was: the write was never started or could not open it.
    /// </summary>
    OperationResult WriteText(string text, out uint sequenceNumber, out bool mayHaveEmptied);

    bool Restore(ClipboardSnapshot snapshot, uint writtenSequence, string writtenText);
}
