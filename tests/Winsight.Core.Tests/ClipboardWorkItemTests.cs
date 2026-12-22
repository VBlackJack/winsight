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
using Winsight.Core.Modules.Clipboard;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class ClipboardWorkItemTests
{
    private const int LongWaitMs = 10_000;
    private const int ShortWaitMs = 20;

    [Fact]
    public void A_work_fault_surfaces_as_the_original_exception()
    {
        ClipboardWorkItem<int> item = new(ThrowBusy);
        item.Run();

        Action wait = () => item.WaitForResult(LongWaitMs);

        wait.Should().ThrowExactly<InvalidOperationException>()
            .WithMessage("clipboard_busy")
            .And.StackTrace.Should().Contain(nameof(ThrowBusy));
    }

    [Fact]
    public void A_timed_out_item_that_has_not_started_never_runs()
    {
        int runs = 0;
        ClipboardWorkItem<int> item = new(() => ++runs);

        Action wait = () => item.WaitForResult(ShortWaitMs);
        wait.Should().Throw<TimeoutException>().WithMessage("*cancelled*");
        item.Run();

        runs.Should().Be(0);
    }

    [Fact]
    public void A_timed_out_item_that_already_started_says_it_may_still_complete()
    {
        using ManualResetEventSlim started = new();
        using ManualResetEventSlim release = new();
        ClipboardWorkItem<bool> item = new(() =>
        {
            started.Set();
            return release.Wait(LongWaitMs, CancellationToken.None);
        });
        Thread owner = new(item.Run);
        owner.Start();
        started.Wait(LongWaitMs, TestContext.Current.CancellationToken).Should().BeTrue();

        Action wait = () => item.WaitForResult(ShortWaitMs);

        wait.Should().Throw<TimeoutException>().WithMessage("*already started*");
        release.Set();
        owner.Join(LongWaitMs).Should().BeTrue();
    }

    private static int ThrowBusy() => throw new InvalidOperationException("clipboard_busy");
}
