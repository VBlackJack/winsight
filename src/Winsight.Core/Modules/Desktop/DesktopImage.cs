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

using Winsight.Core.Modules.Capture;

namespace Winsight.Core.Modules.Desktop;

/// <summary>Which pixels a monitor picture may hold.</summary>
public enum DesktopImageMode
{
    /// <summary>Composed: only the session target's windows are drawn.</summary>
    TargetOnly,

    /// <summary>Composed: every window of a permitted process is drawn.</summary>
    Permitted,

    /// <summary>A plain copy of the monitor.</summary>
    Screen,
}

/// <summary>What the caller allows into a monitor picture.</summary>
public sealed record DesktopImageRequest(
    DesktopImageMode Mode,
    Func<int, bool> MayRead,
    int? TargetProcessId = null,
    double? Scale = null,
    Func<WindowReading, bool>? IsTarget = null);

/// <summary>A monitor picture held in memory, with what maps its pixels back to windows.</summary>
public sealed record DesktopImage(
    byte[] Png, string Source, int MaskedWindows, MonitorCapture Capture, int StretchedWindows = 0)
{
    public const string ComposedSource = "composed";
    public const string ScreenSource = "screen";
}
