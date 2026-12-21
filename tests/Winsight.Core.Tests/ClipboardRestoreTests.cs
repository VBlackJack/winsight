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

using System.ComponentModel;
using FluentAssertions;
using Winsight.Core.Modules.Clipboard;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class ClipboardRestoreTests
{
    [Theory]
    [InlineData(41u, 41u, true)]
    [InlineData(41u, 42u, false)]
    [InlineData(0u, 42u, true)]
    public void The_clipboard_is_restored_only_when_nothing_changed_it_since_the_write(
        uint written, uint current, bool unchanged)
    {
        // 0 means the sequence number could not be read, so there is nothing to compare.
        ClipboardRestore.IsUnchangedSince(written, current).Should().Be(unchanged);
    }

    [Theory]
    [InlineData(true, 0, nameof(ClipboardRestoreOutcome.Full))]
    [InlineData(true, 2, nameof(ClipboardRestoreOutcome.Partial))]
    [InlineData(false, 0, nameof(ClipboardRestoreOutcome.Skipped))]
    [InlineData(false, 2, nameof(ClipboardRestoreOutcome.Skipped))]
    public void The_outcome_reflects_what_the_restore_did(bool restored, int skippedFormats, string expected)
    {
        ClipboardRestore.Run(() => restored, skippedFormats).ToString().Should().Be(expected);
    }

    [Fact]
    public void No_restore_fault_escapes_to_fail_a_paste_that_was_sent()
    {
        Exception[] faults =
        [
            new InvalidOperationException(),
            new TimeoutException(),
            new Win32Exception(),
            new ArgumentNullException("source"),
        ];

        foreach (Exception fault in faults)
        {
            ClipboardRestore.Run(() => throw fault, 0).Should().Be(ClipboardRestoreOutcome.Failed);
        }
    }
}
