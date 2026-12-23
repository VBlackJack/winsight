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

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Winsight.Core.Modules.Lifecycle;

/// <summary>
/// Reads which Windows package an app execution alias launches and which one a
/// process belongs to, so a hand-off can be matched on identity. Every method
/// returns null when it cannot tell.
/// </summary>
internal static class PackageIdentity
{
    private const uint AppExecLinkTag = 0x8000001B;
    private const int AppExecLinkVersion = 3;

    // REPARSE_DATA_BUFFER: tag (4), data length (2), reserved (2), then the data.
    private const int DataLengthOffset = 4;
    private const int DataOffset = 8;
    private const int StringsOffset = DataOffset + sizeof(int);

    private const int MaxReparseDataBytes = 16 * 1024;
    private const int FamilyNameBufferLength = 65;
    private const int AppUserModelIdBufferLength = 130;
    private const uint FsctlGetReparsePoint = 0x000900A8;
    private const uint ShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint QueryLimitedInformation = 0x1000;

    /// <summary>The package family in an app execution alias: the first string after the version.</summary>
    internal static string? ParseAliasPackageFamily(ReadOnlySpan<byte> reparseData)
    {
        if (reparseData.Length < StringsOffset ||
            BinaryPrimitives.ReadUInt32LittleEndian(reparseData) != AppExecLinkTag ||
            BinaryPrimitives.ReadInt32LittleEndian(reparseData[DataOffset..]) != AppExecLinkVersion)
        {
            return null;
        }

        int end = Math.Min(
            reparseData.Length,
            DataOffset + BinaryPrimitives.ReadUInt16LittleEndian(reparseData[DataLengthOffset..]));
        for (int i = StringsOffset; i + 1 < end; i += sizeof(char))
        {
            if (reparseData[i] == 0 && reparseData[i + 1] == 0)
            {
                return i == StringsOffset
                    ? null
                    : Encoding.Unicode.GetString(reparseData[StringsOffset..i]);
            }
        }
        return null;
    }

    public static string? FromAlias(string path)
    {
        using SafeFileHandle file = CreateFile(
            path, 0, ShareAll, IntPtr.Zero, OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero);
        if (file.IsInvalid)
        {
            return null;
        }
        byte[] buffer = new byte[MaxReparseDataBytes];
        return DeviceIoControl(
                file, FsctlGetReparsePoint, IntPtr.Zero, 0, buffer, buffer.Length, out int length, IntPtr.Zero)
            ? ParseAliasPackageFamily(buffer.AsSpan(0, length))
            : null;
    }

    public static string? FromProcess(int processId) =>
        ReadName(processId, FamilyNameBufferLength, GetPackageFamilyName);

    public static string? AppUserModelId(int processId) =>
        ReadName(processId, AppUserModelIdBufferLength, GetApplicationUserModelId);

    private delegate int NameReader(SafeProcessHandle process, ref uint length, char[] name);

    private static string? ReadName(int processId, int bufferLength, NameReader read)
    {
        using SafeProcessHandle process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process.IsInvalid)
        {
            return null;
        }
        char[] buffer = new char[bufferLength];
        uint length = (uint)buffer.Length;
        // The returned length counts the terminating null.
        return read(process, ref length, buffer) == 0 && length > 1
            ? new string(buffer, 0, (int)length - 1)
            : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint controlCode, IntPtr inBuffer, int inBufferSize,
        byte[] outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFamilyName(SafeProcessHandle process, ref uint length, [Out] char[] familyName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, [Out] char[] appId);
}
