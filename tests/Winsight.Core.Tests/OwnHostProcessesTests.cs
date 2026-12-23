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
using Winsight.Core.Modules.Processes;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class OwnHostProcessesTests
{
    private const int Server = 500;
    private const int Client = 400;
    private const int Terminal = 300;
    private const int Shell = 200;

    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly ProcessTableEntry[] Chain =
    [
        new(Server, Client, "winsight-mcp.exe"),
        new(Client, Terminal, "client.exe"),
        new(Terminal, Shell, "terminal.exe"),
        new(Shell, 0, "explorer.exe"),
    ];

    // A higher id started later, so every parent is older than its child.
    private static ProcessStart Started(int id) => new(true, Epoch.AddSeconds(id));

    [Fact]
    public void Parents_up_to_the_shell_are_protected_and_the_server_is_not()
    {
        OwnHostProcesses hosts = OwnHostProcesses.Walk(Chain, Server, null, Started);

        hosts.Any.Should().BeTrue();
        new[] { Client, Terminal }.Should().OnlyContain(id => hosts.IsProtected(id));
        hosts.IsProtected(Server).Should().BeFalse();
        hosts.IsProtected(Shell).Should().BeFalse();
    }

    [Theory]
    [InlineData("services.exe")]
    [InlineData("svchost.exe")]
    [InlineData("EXPLORER.EXE")]
    public void The_walk_stops_at_a_system_parent(string name)
    {
        ProcessTableEntry[] table = [Chain[0], Chain[1], new(Terminal, Shell, name), Chain[3]];

        OwnHostProcesses hosts = OwnHostProcesses.Walk(table, Server, null, Started);

        hosts.IsProtected(Client).Should().BeTrue();
        hosts.IsProtected(Terminal).Should().BeFalse();
    }

    [Fact]
    public void The_walk_stops_at_the_shell_window_process()
    {
        OwnHostProcesses hosts = OwnHostProcesses.Walk(Chain, Server, Terminal, Started);

        hosts.IsProtected(Client).Should().BeTrue();
        hosts.IsProtected(Terminal).Should().BeFalse();
    }

    [Fact]
    public void A_parent_younger_than_its_child_reused_the_id()
    {
        OwnHostProcesses hosts = OwnHostProcesses.Walk(
            Chain, Server, null, id => id == Terminal ? new ProcessStart(true, Epoch.AddSeconds(1000)) : Started(id));

        hosts.IsProtected(Client).Should().BeTrue();
        hosts.IsProtected(Terminal).Should().BeFalse();
    }

    [Fact]
    public void A_cycle_and_a_missing_parent_end_the_walk()
    {
        ProcessTableEntry[] cycle = [Chain[0], new(Client, Terminal, "a.exe"), new(Terminal, Client, "b.exe")];
        ProcessTableEntry[] orphan = [Chain[0], Chain[1]];

        OwnHostProcesses.Walk(cycle, Server, null, _ => new ProcessStart(true, Epoch)).IsProtected(Terminal)
            .Should().BeTrue();
        OwnHostProcesses.Walk(orphan, Server, null, Started).IsProtected(Client).Should().BeTrue();
    }

    [Fact]
    public void A_later_process_with_the_same_id_is_not_protected_and_an_unreadable_one_is()
    {
        ProcessStart now = Started(Client);
        OwnHostProcesses hosts = OwnHostProcesses.Walk(Chain, Server, null, id => id == Client ? now : Started(id));

        now = new ProcessStart(true, Epoch.AddDays(1));
        hosts.IsProtected(Client).Should().BeFalse();
        now = new ProcessStart(true, null);
        hosts.IsProtected(Client).Should().BeTrue();
        now = new ProcessStart(false, null);
        hosts.IsProtected(Client).Should().BeFalse();
    }
}
