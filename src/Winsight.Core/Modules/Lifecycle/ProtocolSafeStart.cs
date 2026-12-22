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

namespace Winsight.Core.Modules.Lifecycle;

/// <summary>
/// Starts an application without lending it the standard handles of this
/// process: when they are pipes or files (the stdio transport), Process.Start
/// would let the application write into the protocol channel and keep it open
/// after this process has gone.
/// </summary>
internal static class ProtocolSafeStart
{
    private const int StdInputId = -10;
    private const int StdOutputId = -11;
    private const int StdErrorId = -12;
    private const uint FileTypeDisk = 0x0001;
    private const uint FileTypePipe = 0x0003;
    private const uint HandleFlagInherit = 0x00000001;
    private static readonly IntPtr InvalidHandle = new(-1);

    // The flags belong to the process: two starts must not save and restore them across each other.
    private static readonly Lock Gate = new();

    public static Process? Start(ProcessStartInfo startInfo) =>
        Start(
            startInfo,
            [GetStdHandle(StdInputId), GetStdHandle(StdOutputId), GetStdHandle(StdErrorId)],
            static info => Process.Start(info));

    /// <summary>
    /// Both measures are needed. CreateNoWindow alone still leaves the handles open
    /// in the child, because .NET always inherits handles. Clearing the inherit flag
    /// alone leaves a console child with handle numbers that mean nothing to it.
    /// </summary>
    internal static T Start<T>(
        ProcessStartInfo startInfo,
        IReadOnlyList<IntPtr> standardHandles,
        Func<ProcessStartInfo, T> start)
    {
        // Standard output and error are often the same handle.
        List<IntPtr> channels = standardHandles
            .Where(IsChannel)
            .Distinct()
            .ToList();
        if (channels.Count == 0)
        {
            // A GUI host, a real console or NUL: nothing to protect.
            return start(startInfo);
        }

        lock (Gate)
        {
            List<IntPtr> cleared = [];
            try
            {
                foreach (IntPtr handle in channels)
                {
                    if (GetHandleInformation(handle, out uint flags)
                        && (flags & HandleFlagInherit) != 0
                        && SetHandleInformation(handle, HandleFlagInherit, 0))
                    {
                        cleared.Add(handle);
                    }
                }

                startInfo.CreateNoWindow = true;
                return start(startInfo);
            }
            finally
            {
                foreach (IntPtr handle in cleared)
                {
                    SetHandleInformation(handle, HandleFlagInherit, HandleFlagInherit);
                }
            }
        }
    }

    private static bool IsChannel(IntPtr handle) =>
        handle != IntPtr.Zero
        && handle != InvalidHandle
        && GetFileType(handle) is FileTypePipe or FileTypeDisk;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetHandleInformation(IntPtr handle, out uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
}
