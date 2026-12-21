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

namespace Winsight.Core.Modules.Clipboard;

internal enum ClipboardRestoreOutcome
{
    Full,
    Partial,
    Skipped,
    Failed,
}

/// <summary>The decisions around putting the saved clipboard back after a paste.</summary>
internal static class ClipboardRestore
{
    /// <summary>
    /// Whether the clipboard still holds what Winsight wrote. A sequence number
    /// of 0 means Windows did not give one, so there is nothing to compare.
    /// </summary>
    public static bool IsUnchangedSince(uint writtenSequence, uint currentSequence) =>
        writtenSequence == 0 || writtenSequence == currentSequence;

    /// <summary>
    /// Whether the saved clipboard may replace the current one. A clipboard
    /// manager or a remote session can rewrite the pasted text, which moves the
    /// sequence number without anyone copying: the text then tells them apart.
    /// </summary>
    public static bool MayRestore(
        uint writtenSequence, uint currentSequence, string writtenText, Func<string?> readCurrentText) =>
        IsUnchangedSince(writtenSequence, currentSequence) ||
        string.Equals(readCurrentText(), writtenText, StringComparison.Ordinal);

    /// <summary>
    /// Run <paramref name="restore"/>, which returns false when it left a newer
    /// clipboard alone. It never throws: the paste has already been sent by now,
    /// and a failure reported to the agent would make it paste a second time.
    /// </summary>
    public static ClipboardRestoreOutcome Run(Func<bool> restore, int skippedFormats)
    {
        try
        {
            if (!restore())
            {
                return ClipboardRestoreOutcome.Skipped;
            }
            return skippedFormats == 0 ? ClipboardRestoreOutcome.Full : ClipboardRestoreOutcome.Partial;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ClipboardRestoreOutcome.Failed;
        }
    }
}
