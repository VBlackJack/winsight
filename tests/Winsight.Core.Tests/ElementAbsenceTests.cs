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
using Winsight.Core.Modules.UiAutomation;
using Xunit;

namespace Winsight.Core.Tests;

/// <summary>Absence is proven by a complete walk that matched nothing, never by a failed lookup.</summary>
public sealed class ElementAbsenceTests
{
    private const int ShortTimeoutMs = 200;
    private static readonly ElementLocator Dialog = new(Name: "Saving");

    [Theory]
    [InlineData(0, 0, null, ElementLookupStatus.WindowNotFound)]
    [InlineData(1, 0, null, ElementLookupStatus.None)]
    [InlineData(1, 0, 2, ElementLookupStatus.None)]
    [InlineData(1, 1, null, ElementLookupStatus.Found)]
    [InlineData(1, 2, null, ElementLookupStatus.Ambiguous)]
    [InlineData(1, 2, 1, ElementLookupStatus.Found)]
    [InlineData(1, 2, 2, ElementLookupStatus.IndexOutOfRange)]
    public void Lookups_name_how_they_ended(int windows, int matches, int? index, ElementLookupStatus expected)
    {
        ElementProbe.Classify(windows, matches, index).Should().Be(expected);
    }

    [Theory]
    [InlineData(ElementLookupStatus.None, true, true)]
    [InlineData(ElementLookupStatus.WindowNotFound, true, true)]
    [InlineData(ElementLookupStatus.None, false, false)]
    [InlineData(ElementLookupStatus.WindowNotFound, false, false)]
    [InlineData(ElementLookupStatus.Ambiguous, true, false)]
    [InlineData(ElementLookupStatus.IndexOutOfRange, true, false)]
    [InlineData(ElementLookupStatus.Found, true, false)]
    public void Only_a_complete_walk_without_a_match_proves_absence(
        ElementLookupStatus status, bool complete, bool proven)
    {
        ElementProbe probe = new(OperationResult.Failure("lookup failed"), status, complete);

        probe.ProvesAbsence.Should().Be(proven);
    }

    [Fact]
    public void Not_exists_keeps_polling_while_the_walk_is_incomplete()
    {
        int polls = 0;
        ElementWaiter waiter = new((_, _) => new ElementWaiter.PollResult(
            true, 0, null, Complete: ++polls > 1));

        OperationResult result = waiter.Wait(1, Dialog, WaitCondition.NotExists, ShortTimeoutMs, 50, cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        polls.Should().Be(2);
    }

    [Fact]
    public void Not_exists_times_out_saying_the_walk_never_completed()
    {
        ElementWaiter waiter = new((_, _) => new ElementWaiter.PollResult(
            true, 0, null, Complete: false));

        OperationResult result = waiter.Wait(1, Dialog, WaitCondition.NotExists, ShortTimeoutMs, 50, cancellationToken: TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("never completed");
    }
}
