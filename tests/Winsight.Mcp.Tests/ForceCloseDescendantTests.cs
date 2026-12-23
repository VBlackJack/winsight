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

using System.Text.Json;
using FluentAssertions;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Tools;
using Xunit;

namespace Winsight.Mcp.Tests;

/// <summary>force=true kills a tree: the deny list covers all of it.</summary>
public sealed class ForceCloseDescendantTests : IDisposable
{
    private const string Denied = ToolAccessPolicy.DeniedProcessNamesVariable;
    private const int RootPid = 999_999_900;
    private const int ChildPid = 999_999_890;

    private readonly GuardrailScope _scope = new GuardrailScope();
    private readonly GuardSeams _seams = new();

    public ForceCloseDescendantTests()
    {
        _scope.Set(Denied, "keepass");
        // The root process does not exist: a close that gets through reports it gone.
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == ChildPid ? "keepass" : "files");
        ToolAccessPolicy.IsOwnHost = _ => false;
        ToolAccessPolicy.ReadSessionLock = () => null;
        ToolAccessPolicy.ReadYield = () => null;
    }

    public void Dispose()
    {
        _seams.Dispose();
        _scope.Dispose();
    }

    [Fact]
    public void A_denied_descendant_keeps_the_tree_alive()
    {
        ToolAccessPolicy.ListDescendants = _ => [ChildPid];

        JsonElement result = Close();

        GuardrailScope.Code(result).Should().Be("policy_denied", result.ToString());
        result.GetProperty("error").GetString().Should().Contain($"{ChildPid} (keepass)");
    }

    [Fact]
    public void A_process_list_that_cannot_be_read_refuses()
    {
        ToolAccessPolicy.ListDescendants = _ => null;

        GuardrailScope.Code(Close()).Should().Be("policy_denied");
    }

    [Fact]
    public void Allow_lists_are_not_applied_to_descendants()
    {
        _scope.Set(Denied, null).Set(ToolAccessPolicy.AllowedProcessIdsVariable, $"{RootPid}");
        ToolAccessPolicy.ListDescendants = _ => throw new InvalidOperationException("not to be read");

        ToolAccessPolicy.DeniedDescendantRefusal(RootPid).Should().BeNull();
    }

    private static JsonElement Close() => GuardrailScope.Parse(LifecycleTool.CloseApp(
        new AppLauncher(new WindowDiscovery()), new SessionTarget(), force: true, processId: RootPid));
}
