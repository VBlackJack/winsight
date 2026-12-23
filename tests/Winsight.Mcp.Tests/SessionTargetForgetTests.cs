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
using Winsight.Core.Modules.Lifecycle;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

public sealed class SessionTargetForgetTests
{
    private const int Closed = 999_999_930;
    private const int Kept = 999_999_920;

    [Fact]
    public void Only_what_points_at_the_closed_process_is_dropped()
    {
        SessionTarget target = new();
        target.Set(Kept, "editor");
        target.Set(Closed, "viewer");
        target.Set(Closed, "second");

        target.Forget(Closed);

        target.ProcessId.Should().BeNull();
        target.Aliases.Should().ContainSingle().Which.Key.Should().Be("editor");
    }

    [Fact]
    public void Closing_another_process_keeps_the_default_and_the_other_aliases()
    {
        UnlockedSession.Require();
        using GuardrailScope scope = new GuardrailScope().Set(ToolAccessPolicy.DryRunVariable, null);
        SessionTarget target = new();
        target.Set(Closed, "viewer");
        target.Set(Kept, "editor");

        // The process does not exist, so closing it succeeds without touching anything.
        string json = LifecycleTool.CloseApp(new AppLauncher(new Winsight.Core.Modules.UiAutomation.WindowDiscovery()), target, processId: Closed);

        GuardrailScope.Parse(json).GetProperty("success").GetBoolean().Should().BeTrue(json);
        target.ProcessId.Should().Be(Kept);
        target.Aliases.Keys.Should().Equal("editor");
    }
}
