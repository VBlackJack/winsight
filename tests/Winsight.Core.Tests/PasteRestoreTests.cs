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
using Winsight.Core.Modules.Clipboard;
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>
/// What a paste does to the clipboard when it stops before the chord: nothing
/// here touches the real clipboard or sends a key.
/// </summary>
public sealed class PasteRestoreTests
{
    private static readonly TypeKeysResult Sent = new("paste", 5, 1, "lab", null);

    [Fact]
    public void A_write_that_never_reached_the_clipboard_restores_nothing()
    {
        FakeClipboard clipboard = new() { WriteFails = true, Emptied = false };

        OperationResult result = Paste(clipboard);

        result.Success.Should().BeFalse();
        clipboard.Restores.Should().Be(0);
        ((TypeKeysResult)result.Data!).Restored.Should().Be("untouched");
    }

    [Fact]
    public void A_write_that_failed_after_emptying_is_restored()
    {
        FakeClipboard clipboard = new() { WriteFails = true, Emptied = true };

        OperationResult result = Paste(clipboard);

        clipboard.Restores.Should().Be(1);
        ((TypeKeysResult)result.Data!).Restored.Should().Be("full");
    }

    private static OperationResult Paste(FakeClipboard clipboard) =>
        ActionInvoker.PasteText(
            clipboard, "hello", 0, () => false, Sent,
            ProcessIntegrity.Compare(
                new ProcessIntegrityInfo(ProcessIntegrity.RidMedium, "medium", false, null),
                new ProcessIntegrityInfo(ProcessIntegrity.RidMedium, "medium", false, null)));

    private sealed class FakeClipboard : IPasteClipboard
    {
        public bool WriteFails { get; init; }

        public bool Emptied { get; init; }

        public int Restores { get; private set; }

        public ClipboardSnapshot Capture() => new([], []);

        public OperationResult WriteText(string text, out uint sequenceNumber, out bool mayHaveEmptied)
        {
            sequenceNumber = 0;
            mayHaveEmptied = Emptied;
            return WriteFails ? OperationResult.Failure("clipboard_busy: held open.") : OperationResult.Ok();
        }

        public bool Restore(ClipboardSnapshot snapshot, uint writtenSequence, string writtenText)
        {
            Restores++;
            return true;
        }
    }
}
