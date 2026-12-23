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

namespace Winsight.Core.Modules.Desktop;

/// <summary>
/// When Windows stretches a window: its application does not follow the scale of its
/// monitor, so it prints smaller than the rectangle it takes on screen.
/// </summary>
internal static class WindowStretch
{
    // The DPI_AWARENESS values of Windows.
    internal const int Unaware = 0;
    internal const int SystemAware = 1;

    /// <summary>False when a value could not be read (negative awareness, or a DPI of zero).</summary>
    public static bool IsStretched(int awareness, uint windowDpi, uint monitorDpi) =>
        awareness is Unaware or SystemAware &&
        windowDpi != 0 && monitorDpi != 0 && windowDpi != monitorDpi;
}
