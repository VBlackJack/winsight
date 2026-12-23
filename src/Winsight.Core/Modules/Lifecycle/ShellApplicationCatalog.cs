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

namespace Winsight.Core.Modules.Lifecycle;

/// <summary>Reads the shell application folder (the list behind the Start menu). Starts nothing.</summary>
internal sealed class ShellApplicationCatalog : IApplicationCatalog
{
    private const uint NormalDisplayName = 0;
    private const uint ParentRelativeParsingName = 0x80018001;
    private const int NoMoreItems = 1;
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(20);
    private static readonly Guid AppsFolderId = new("1e87508d-89c2-42f0-8a7e-645a0f50ca58");
    private static readonly Guid EnumItemsHandlerId = new("94f60519-2850-4924-aa5a-d15e84868039");

    public IReadOnlyList<InstalledApplication> List() =>
        StaThread.Run(Read, ReadLimit, "The shell application folder");

    public string? PackagedExecutableName(InstalledApplication application) =>
        PackageManifest.ExecutableName(application);

    private static List<InstalledApplication> Read()
    {
        PropertyKey target = Key("System.Link.TargetParsingPath");
        PropertyKey arguments = Key("System.Link.Arguments");
        PropertyKey appId = Key("System.AppUserModel.ID");
        PropertyKey family = Key("System.AppUserModel.PackageFamilyName");

        SHGetKnownFolderItem(AppsFolderId, 0, IntPtr.Zero, typeof(IShellItem).GUID, out object folder);
        ((IShellItem)folder).BindToHandler(
            IntPtr.Zero, EnumItemsHandlerId, typeof(IEnumShellItems).GUID, out object enumerator);
        IEnumShellItems items = (IEnumShellItems)enumerator;

        List<InstalledApplication> applications = [];
        while (HasItem(items.Next(1, out IShellItem item, out uint fetched), fetched))
        {
            IShellItem2 properties = (IShellItem2)item;
            string name = DisplayName(item, NormalDisplayName);
            string id = Text(properties, appId) ?? DisplayName(item, ParentRelativeParsingName);
            applications.Add(new InstalledApplication(
                name, id, Text(properties, target), Text(properties, arguments), Text(properties, family)));
            Marshal.ReleaseComObject(item);
        }
        return applications;
    }

    // A failure must not read as the end of the list: the catalogue would be cut short.
    internal static bool HasItem(int result, uint fetched)
    {
        Marshal.ThrowExceptionForHR(result);
        return result != NoMoreItems && fetched == 1;
    }

    private static PropertyKey Key(string canonicalName)
    {
        PSGetPropertyKeyFromName(canonicalName, out PropertyKey key);
        return key;
    }

    private static string DisplayName(IShellItem item, uint form)
    {
        item.GetDisplayName(form, out string name);
        return name;
    }

    // Null when the entry has no such property.
    private static string? Text(IShellItem2 item, PropertyKey key)
    {
        if (item.GetString(ref key, out IntPtr value) < 0)
        {
            return null;
        }
        try
        {
            string? text = Marshal.PtrToStringUni(value);
            return string.IsNullOrEmpty(text) ? null : text;
        }
        finally
        {
            Marshal.FreeCoTaskMem(value);
        }
    }

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetKnownFolderItem(
        [MarshalAs(UnmanagedType.LPStruct)] Guid folderId,
        uint flags,
        IntPtr token,
        [MarshalAs(UnmanagedType.LPStruct)] Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out object item);

    [DllImport("propsys.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void PSGetPropertyKeyFromName(string name, out PropertyKey key);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public int PropertyId;
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(
            IntPtr bindContext,
            [MarshalAs(UnmanagedType.LPStruct)] Guid handlerId,
            [MarshalAs(UnmanagedType.LPStruct)] Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out object handler);

        void GetParent(out IShellItem parent);

        void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    // The methods before GetString only hold their place in the table.
    [ComImport]
    [Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        void BindToHandler();

        void GetParent();

        void GetDisplayName();

        void GetAttributes();

        void Compare();

        void GetPropertyStore();

        void GetPropertyStoreWithCreateObject();

        void GetPropertyStoreForKeys();

        void GetPropertyDescriptionList();

        void Update();

        void GetProperty();

        void GetClassId();

        void GetFileTime();

        void GetInt32();

        [PreserveSig]
        int GetString(ref PropertyKey key, out IntPtr value);
    }

    [ComImport]
    [Guid("70629033-e363-4a28-a567-0db78006e6d7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig]
        int Next(uint count, out IShellItem item, out uint fetched);
    }
}
