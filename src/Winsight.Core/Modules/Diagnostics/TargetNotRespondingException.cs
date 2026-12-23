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

using System.Globalization;

namespace Winsight.Core.Modules.Diagnostics;

/// <summary>
/// The thread of a window did not answer in time: the application is frozen, or
/// busy for too long. Its content is unknown, so no value may be made up for it.
/// </summary>
public sealed class TargetNotRespondingException : InvalidOperationException
{
    public const string Code = "target_not_responding";

    /// <summary>The surface hint of a scene whose window did not answer.</summary>
    public static readonly string SceneHint =
        $"{Code}: the window did not answer in time. Wait and observe again; " +
        "capture_screenshot(captureSource=\"screen\") still shows it when it is visible.";

    private const string Advice =
        "It may be busy: try again later. If the window is visible, " +
        "capture_screenshot(captureSource=\"screen\") does not need its answer.";

    public TargetNotRespondingException(long windowHandle, int processId, string consequence)
        : base(string.Create(
            CultureInfo.InvariantCulture,
            $"{Code}: window 0x{windowHandle:x} of process {processId} did not answer in time, so {consequence}. {Advice}"))
    {
        WindowHandle = windowHandle;
    }

    public long WindowHandle { get; }
}
