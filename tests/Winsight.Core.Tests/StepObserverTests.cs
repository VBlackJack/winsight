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
using Winsight.Core.Modules.Orchestration;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class StepObserverTests
{
    private static readonly BatchStep Wait = new("wait", ProcessId: 1, AutomationId: "X", Condition: "exists");

    private sealed class Recorder(bool throws) : IStepObserver
    {
        public List<string> Events { get; } = new();

        public void Starting(int index) => Record($"start {index}");

        public void Finished(StepResult result) => Record($"end {result.Index} {result.Success}");

        private void Record(string text)
        {
            Events.Add(text);
            if (throws)
            {
                throw new InvalidOperationException("listener");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_step_is_announced_and_a_failing_listener_changes_nothing(bool throws)
    {
        Recorder observer = new(throws);

        BatchResult result = FakeStepWaits.Runner(new FakeStepWaits()).Run(
            new[] { Wait, Wait }, null, true, null, false, true, observer, TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue();
        result.Steps.Should().HaveCount(2);
        observer.Events.Should().Equal("start 0", "end 0 True", "start 1", "end 1 True");
    }
}
