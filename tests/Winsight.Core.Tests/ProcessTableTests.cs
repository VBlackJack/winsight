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

using System.Diagnostics;
using System.Runtime.InteropServices;
using FluentAssertions;
using Winsight.Core.Modules.Processes;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class ProcessTableTests
{
    private const int ProcessBasicInformationClass = 0;

    // Process ids are multiples of four, far below this one.
    private const int MissingProcessId = int.MaxValue - 3;

    [Fact]
    public void Own_process_has_its_parent_its_name_and_its_command_line()
    {
        ProcessTableEntry own = Snapshot().Single(entry => entry.ProcessId == Environment.ProcessId);

        own.ParentProcessId.Should().Be(ParentReportedByTheKernel());
        own.Name.Should().BeEquivalentTo(Path.GetFileName(Environment.ProcessPath));
        ProcessTable.TryReadCommandLine(Environment.ProcessId)
            .Should().Be(Marshal.PtrToStringUni(GetCommandLineW()));
    }

    [Fact]
    public void A_hidden_child_keeps_accents_spaces_and_quotes_in_its_command_line()
    {
        const string Arguments = "/d /c \"pause & rem \u00e9t\u00e9  \u00e0 \"two words\"\"";
        ProcessStartInfo startInfo = new(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        using Process child = Process.Start(startInfo)!;
        try
        {
            ProcessTableEntry entry = Snapshot().Single(candidate => candidate.ProcessId == child.Id);

            entry.ParentProcessId.Should().Be(Environment.ProcessId);
            entry.Name.Should().BeEquivalentTo("cmd.exe");
            ProcessTable.TryReadCommandLine(child.Id).Should().EndWith(Arguments);
        }
        finally
        {
            child.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void A_process_that_does_not_exist_has_no_entry_and_no_command_line()
    {
        Snapshot().Should().NotContain(entry => entry.ProcessId == MissingProcessId);
        ProcessTable.TryReadCommandLine(MissingProcessId).Should().BeNull();
    }

    private static IReadOnlyList<ProcessTableEntry> Snapshot()
    {
        ProcessTable.TrySnapshot(out IReadOnlyList<ProcessTableEntry> entries, out int error)
            .Should().BeTrue("error {0}", error);
        return entries;
    }

    private static int ParentReportedByTheKernel()
    {
        using Process own = Process.GetCurrentProcess();
        ProcessBasicInformation information = default;
        NtQueryInformationProcess(
                own.Handle, ProcessBasicInformationClass, ref information,
                Marshal.SizeOf<ProcessBasicInformation>(), out _)
            .Should().Be(0);
        return checked((int)information.InheritedFromUniqueProcessId);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr process, int informationClass, ref ProcessBasicInformation information, int length, out int returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCommandLineW();
}
