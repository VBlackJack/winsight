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
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Winsight.Core.Modules.Lifecycle;

/// <summary>
/// A handle on a process that the shell started. It is opened while the process
/// runs, so that the exit code can still be read once it has ended.
/// </summary>
internal sealed class ActivatedProcess : ILaunchedProcess
{
    private const uint Synchronize = 0x00100000;
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Signaled = 0;

    private readonly SafeProcessHandle _handle;

    private ActivatedProcess(int id, SafeProcessHandle handle)
    {
        Id = id;
        _handle = handle;
    }

    public int Id { get; }

    public bool HasExited => WaitForSingleObject(_handle, 0) == Signaled;

    public int ExitCode => GetExitCodeProcess(_handle, out uint code)
        ? unchecked((int)code)
        : throw new Win32Exception(Marshal.GetLastWin32Error());

    /// <summary>Null when the process is already gone or cannot be opened.</summary>
    public static ActivatedProcess? Open(int processId)
    {
        SafeProcessHandle handle = OpenProcess(Synchronize | QueryLimitedInformation, false, processId);
        if (!handle.IsInvalid)
        {
            return new ActivatedProcess(processId, handle);
        }
        handle.Dispose();
        return null;
    }

    public void Refresh()
    {
    }

    public void Dispose() => _handle.Dispose();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);
}
