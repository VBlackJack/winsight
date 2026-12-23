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

/// <summary>Starts a packaged application by its id, as the shell does, without ShellExecute.</summary>
internal static class PackagedActivation
{
    private const uint NoOptions = 0;
    private static readonly TimeSpan ActivationLimit = TimeSpan.FromSeconds(30);

    /// <summary>The id of the activated process.</summary>
    public static int Activate(string appId, string? arguments) =>
        StaThread.Run(
            () =>
            {
                IApplicationActivationManager manager = (IApplicationActivationManager)new ActivationManager();
                manager.ActivateApplication(appId, arguments, NoOptions, out uint processId);
                return (int)processId;
            },
            ActivationLimit,
            "Package activation");

    [ComImport]
    [Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c")]
    private class ActivationManager
    {
    }

    [ComImport]
    [Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        void ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
            uint options,
            out uint processId);
    }
}
