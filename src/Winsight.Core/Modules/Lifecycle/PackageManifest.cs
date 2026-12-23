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
using System.Xml;
using System.Xml.Linq;

namespace Winsight.Core.Modules.Lifecycle;

/// <summary>Reads which program a packaged application runs, from the manifest of its installed package.</summary>
internal static class PackageManifest
{
    private const string FileName = "AppxManifest.xml";
    private const string ApplicationElement = "Application";
    private const string IdAttribute = "Id";
    private const string ExecutableAttribute = "Executable";
    private const char ApplicationIdSeparator = '!';
    private const int Success = 0;
    private const int InsufficientBuffer = 122;

    /// <summary>The executable file name of this entry, or null when it cannot be told.</summary>
    public static string? ExecutableName(InstalledApplication application)
    {
        int separator = application.AppId.IndexOf(ApplicationIdSeparator, StringComparison.Ordinal);
        if (application.PackageFamily is not { } family || separator < 0)
        {
            return null;
        }
        string applicationId = application.AppId[(separator + 1)..];

        // One family can have several installed packages: they must agree.
        List<string?> names = [.. InstallPaths(family).Select(path => Read(path, applicationId))];
        return names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? names[0] : null;
    }

    internal static string? Parse(XDocument manifest, string applicationId)
    {
        string? executable = manifest
            .Descendants()
            .Where(e => e.Name.LocalName == ApplicationElement)
            .FirstOrDefault(e => string.Equals(
                (string?)e.Attribute(IdAttribute), applicationId, StringComparison.OrdinalIgnoreCase))
            ?.Attribute(ExecutableAttribute)?.Value;
        return string.IsNullOrWhiteSpace(executable) ? null : Path.GetFileName(executable);
    }

    private static string? Read(string installPath, string applicationId)
    {
        try
        {
            return Parse(XDocument.Load(Path.Combine(installPath, FileName)), applicationId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    // Empty when the family has no installed package or cannot be queried.
    private static List<string> InstallPaths(string family)
    {
        uint count = 0;
        uint length = 0;
        if (GetPackagesByPackageFamily(family, ref count, null, ref length, IntPtr.Zero) != InsufficientBuffer)
        {
            return [];
        }

        IntPtr[] fullNames = new IntPtr[count];
        char[] buffer = new char[length];
        // The returned names point into the buffer: it must not move while they are read.
        GCHandle pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            int status = GetPackagesByPackageFamily(
                family, ref count, fullNames, ref length, pinned.AddrOfPinnedObject());
            if (status != Success)
            {
                return [];
            }
            return
            [
                .. fullNames.Take((int)count)
                    .Select(name => InstallPath(Marshal.PtrToStringUni(name)!))
                    .OfType<string>(),
            ];
        }
        finally
        {
            pinned.Free();
        }
    }

    private static string? InstallPath(string fullName)
    {
        uint length = 0;
        if (GetPackagePathByFullName(fullName, ref length, null) != InsufficientBuffer)
        {
            return null;
        }
        char[] path = new char[length];
        // The returned length counts the terminating null.
        return GetPackagePathByFullName(fullName, ref length, path) == Success
            ? new string(path, 0, (int)length - 1)
            : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackagesByPackageFamily(
        string packageFamilyName, ref uint count, [Out] IntPtr[]? packageFullNames,
        ref uint bufferLength, IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackagePathByFullName(
        string packageFullName, ref uint pathLength, [Out] char[]? path);
}
