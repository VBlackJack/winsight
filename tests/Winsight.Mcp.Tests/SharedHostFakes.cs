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
using System.Text.Json;
using Winsight.Core.Models;
using Winsight.Core.Modules.Lifecycle;
using Winsight.Mcp.Tools;

namespace Winsight.Mcp.Tests;

/// <summary>
/// A frame host that shows one launched application beside another one, with the
/// processes and windows the guards read. Nothing is started.
/// </summary>
internal sealed class FrameDesktop : ILaunchEnvironment, ICloseableProcess, ILaunchedProcess, IDisposable
{
    public const int FramePid = 999_999_810;
    public const int AppPid = 999_999_800;
    public const int OtherAppPid = 999_999_790;
    public const long Frame = 0x7FFF_AA00;
    public const long OtherFrame = 0x7FFF_BB00;
    public const long Owned = 0x7FFF_AA10;
    public const string Title = "Calculator";
    public const string OtherTitle = "Private mail";
    public const string AppId = "Vendor.Calc_abc!App";
    public const string HostName = "ApplicationFrameHost";

    private readonly GuardSeams _seams = new();
    private long _elapsedMs;
    private bool _activated;

    public FrameDesktop()
    {
        ToolAccessPolicy.ReadProcessName = id =>
            new ProcessNameReading(true, id == FramePid ? HostName : "calc");
        ToolAccessPolicy.HostedByFrame = _ => [];
        ToolAccessPolicy.HostedInWindow = handle => Hosted(handle);
        ToolAccessPolicy.IsOwnHost = _ => false;
        ToolAccessPolicy.ReadSessionLock = () => null;
        ToolAccessPolicy.ReadYield = () => null;
        ToolAccessPolicy.Wait = _ => { };
    }

    public GuardrailScope Scope { get; } = new GuardrailScope()
        .Set(ToolAccessPolicy.DryRunVariable, null)
        .Set(ToolAccessPolicy.AllowOwnHostVariable, null)
        .Set(ToolAccessPolicy.AllowedExecutablePathsVariable, null)
        .Set(ToolAccessPolicy.AllowedProcessIdsVariable, null)
        .Set(ToolAccessPolicy.AllowedProcessNamesVariable, null)
        .Set(ToolAccessPolicy.DeniedProcessNamesVariable, null);

    /// <summary>A minimized packaged application is detached from its frame.</summary>
    public bool Detached { get; set; }

    /// <summary>The frames stay open when asked to close.</summary>
    public bool Stays { get; set; }

    /// <summary>The application the launched frame shows now.</summary>
    public int Shown { get; set; } = AppPid;

    /// <summary>The launched frame was closed by someone else.</summary>
    public bool Gone { get; set; }

    /// <summary>The frame host process itself has ended.</summary>
    public bool HostEnded { get; set; }

    public List<long> ClosePosted { get; } = [];

    public int MainWindowCloses { get; private set; }

    public IReadOnlyList<int> Hosted(long handle) =>
        Detached ? [] : handle == Frame ? [Shown] : handle == OtherFrame ? [OtherAppPid] : [];

    public JsonElement Launch(SessionTarget target, string? alias = null, bool setAsTarget = true) =>
        GuardrailScope.Parse(LifecycleTool.LaunchApp(
            new AppLauncher(this, new Catalog()), target,
            new ApplicationProfiles(Path.Combine(Scope.Directory, "profiles")), app: "Calculator",
            setAsTarget: setAsTarget, alias: alias));

    public JsonElement Close(SessionTarget target, bool force = false, int? processId = null, long? windowHandle = null) =>
        GuardrailScope.Parse(LifecycleTool.CloseApp(
            new AppLauncher(this), target, force, processId, timeoutMs: 200, windowHandle: windowHandle));

    public int Id => AppPid;
    public bool HasExited => false;
    public int ExitCode => 0;

    public IReadOnlyList<WindowDescriptor> ListWindows(int? processId) => !_activated && processId is null
        ? []
        :
        [
            Window(Frame, Title),
            Window(OtherFrame, OtherTitle),
            Window(Owned, "Owned dialog") with { OwnerHandle = Frame },
        ];

    private static WindowDescriptor Window(long handle, string title) =>
        new(FramePid, handle, title, HostName, false, 0, 0, 300, 200);

    public int ActivateApplication(string appId, string? arguments)
    {
        _activated = true;
        return AppPid;
    }

    public IReadOnlyList<int> HostedByWindow(long windowHandle) => Hosted(windowHandle);

    public int? WindowOwner(long windowHandle) =>
        HostEnded || (Gone && windowHandle == Frame) || (ClosePosted.Contains(windowHandle) && !Stays)
            ? null
            : FramePid;

    public bool WindowExists(long windowHandle) => !ClosePosted.Contains(windowHandle);

    public int PostClose(long windowHandle)
    {
        ClosePosted.Add(windowHandle);
        return 0;
    }

    public ICloseableProcess? FindProcess(int processId) => HostEnded ? null : this;

    public bool CloseMainWindow()
    {
        MainWindowCloses++;
        return true;
    }

    public bool WaitForExit(int milliseconds)
    {
        Sleep(milliseconds);
        return false;
    }

    public void KillTree() => throw new InvalidOperationException("A shared host is never killed.");

    public ILaunchedProcess Start(ProcessStartInfo startInfo) => throw new NotSupportedException();

    public bool FileExists(string path) => true;

    public string? AliasPackageFamily(string path) => null;

    public string? ProcessPackageFamily(int processId) => null;

    public long ElapsedMs() => _elapsedMs;

    public void Sleep(int milliseconds) => _elapsedMs += milliseconds;

    public void Refresh()
    {
    }

    public void Dispose()
    {
    }

    /// <summary>Restores the seams and variables; the launcher disposes the process handles itself.</summary>
    public void Restore()
    {
        _seams.Dispose();
        Scope.Dispose();
    }

    private sealed class Catalog : IApplicationCatalog
    {
        public IReadOnlyList<InstalledApplication> List() =>
            [new InstalledApplication("Calculator", AppId, PackageFamily: "Vendor.Calc_abc")];

        public string? PackagedExecutableName(InstalledApplication application) => "calc.exe";
    }
}
