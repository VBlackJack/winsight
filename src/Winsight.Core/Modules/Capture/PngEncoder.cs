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

using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.Versioning;

namespace Winsight.Core.Modules.Capture;

/// <summary>
/// The only way this product saves a PNG. System.Drawing fills its table of
/// encoders on the first save, without a lock: a save running at the same time
/// can read the table half filled and fail with a null encoder. The type
/// initializer makes that first save alone.
/// </summary>
[SupportedOSPlatform("windows")]
public static class PngEncoder
{
    static PngEncoder()
    {
        using Bitmap pixel = new(1, 1);
        using MemoryStream discarded = new();
        pixel.Save(discarded, ImageFormat.Png);
    }

    public static void Save(Image image, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(image);
        image.Save(stream, ImageFormat.Png);
    }

    public static void Save(Image image, string path)
    {
        ArgumentNullException.ThrowIfNull(image);
        image.Save(path, ImageFormat.Png);
    }
}
