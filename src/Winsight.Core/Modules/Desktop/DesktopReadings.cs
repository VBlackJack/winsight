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

using Winsight.Core.Models;

namespace Winsight.Core.Modules.Desktop;

/// <summary>One monitor as Windows reports it, in physical pixels of the virtual desktop.</summary>
public sealed record MonitorReading(bool Primary, WindowBounds Bounds, WindowBounds WorkArea, int Dpi);

/// <summary>
/// One visible top-level window as Windows reports it. <see cref="Bounds"/> is the
/// window rectangle; <see cref="Frame"/> is the DWM visible frame, without the
/// invisible resize border, when Windows gives it.
/// </summary>
public sealed record WindowReading(
    long Handle,
    int ProcessId,
    string ProcessName,
    string Title,
    string ClassName,
    WindowBounds Bounds,
    WindowBounds? Frame = null,
    bool IsForeground = false,
    bool IsMinimized = false,
    bool IsMaximized = false,
    bool IsCloaked = false,
    bool IsToolWindow = false,
    bool IsZeroAlpha = false,
    bool IsClickThrough = false,
    bool IsHung = false,
    bool IsStretched = false);
