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

using System.Runtime.Versioning;
using Winsight.Core.Modules.Capture;

namespace Winsight.Core.Modules.Desktop;

/// <summary>How much a monitor picture is reduced.</summary>
[SupportedOSPlatform("windows")]
public static class DesktopImageSizing
{
    /// <summary>Longest edge of the image when the caller names no scale.</summary>
    public const int DefaultLongEdge = 1568;

    /// <summary>Longest edge an explicit scale can reach.</summary>
    public const int MaxLongEdge = 2576;

    /// <summary>The scale applied to a monitor of this size; the requested one is already validated.</summary>
    public static double Scale(int width, int height, double? requested)
    {
        int longEdge = Math.Max(width, height);
        double limit = (double)(requested is null ? DefaultLongEdge : MaxLongEdge) / longEdge;
        return Math.Min(requested ?? CaptureImage.FullScale, Math.Min(CaptureImage.FullScale, limit));
    }
}
