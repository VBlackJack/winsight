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

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Winsight.Core.Modules.Processes;

internal sealed record ProcessTableEntry(int ProcessId, int ParentProcessId, string Name);

internal delegate bool ProcessSnapshotSource(out IReadOnlyList<ProcessTableEntry> entries, out int error);

/// <summary>
/// Native view of the running processes: ids, parents and image names from a
/// tool help snapshot, and one command line at a time. WMI answers the same
/// questions but takes seconds on a busy machine and has no timeout.
/// </summary>
internal static class ProcessTable
{
    private const uint SnapProcessFlag = 0x00000002;
    private const int NoMoreFilesError = 18;
    private const uint QueryLimitedInformation = 0x1000;
    private const int CommandLineInformationClass = 60;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);
    private const int StatusBufferOverflow = unchecked((int)0x80000005);
    private const int MaxSizeAttempts = 3;

    // A command line holds at most 32767 UTF-16 characters, plus its descriptor.
    private const int MaxCommandLineBytes = 128 * 1024;
    private static readonly IntPtr InvalidHandle = new(-1);

    /// <summary>Every running process, in the order the system lists them.</summary>
    public static bool TrySnapshot(out IReadOnlyList<ProcessTableEntry> entries, out int error)
    {
        List<ProcessTableEntry> found = [];
        entries = found;
        error = 0;

        IntPtr snapshot = CreateToolhelp32Snapshot(SnapProcessFlag, 0);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandle)
        {
            error = Marshal.GetLastWin32Error();
            return false;
        }

        try
        {
            ProcessEntry32W entry = new() { Size = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (!Process32FirstW(snapshot, ref entry))
            {
                error = Marshal.GetLastWin32Error();
                return false;
            }
            do
            {
                found.Add(new ProcessTableEntry(
                    (int)entry.ProcessId, (int)entry.ParentProcessId, entry.ExeFile ?? string.Empty));
            }
            while (Process32NextW(snapshot, ref entry));

            // A list cut short would read as "no such process".
            error = Marshal.GetLastWin32Error();
            if (error != NoMoreFilesError)
            {
                return false;
            }
            error = 0;
            return true;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    /// <summary>The command line of a process, or null when it cannot be read.</summary>
    public static string? TryReadCommandLine(int processId)
    {
        using SafeProcessHandle process = OpenProcess(QueryLimitedInformation, false, (uint)processId);
        if (process.IsInvalid)
        {
            return null;
        }

        int status = NtQueryInformationProcess(
            process, CommandLineInformationClass, IntPtr.Zero, 0, out int size);
        for (int attempt = 0; attempt < MaxSizeAttempts; attempt++)
        {
            if (status is not (StatusInfoLengthMismatch or StatusBufferTooSmall or StatusBufferOverflow)
                || size <= 0 || size > MaxCommandLineBytes)
            {
                return null;
            }

            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                status = NtQueryInformationProcess(
                    process, CommandLineInformationClass, buffer, size, out int needed);
                if (status >= 0)
                {
                    UnicodeString text = Marshal.PtrToStructure<UnicodeString>(buffer);
                    return text.Buffer == IntPtr.Zero
                        ? string.Empty
                        : Marshal.PtrToStringUni(text.Buffer, text.Length / sizeof(char));
                }
                size = needed;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32W entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32W entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        SafeProcessHandle process, int informationClass, IntPtr information, int length, out int returnLength);
}
