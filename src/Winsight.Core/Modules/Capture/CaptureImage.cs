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
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.Versioning;
using Winsight.Core.Models;

namespace Winsight.Core.Modules.Capture;

/// <summary>Cropping and downscaling of a captured window image.</summary>
[SupportedOSPlatform("windows")]
public static class CaptureImage
{
    public const double MinScale = 0.1;
    public const double FullScale = 1.0;

    /// <summary>Null when the scale is usable, else why it is not.</summary>
    public static string? ValidateScale(double scale) =>
        scale is >= MinScale and <= FullScale
            ? null
            : string.Create(
                CultureInfo.InvariantCulture,
                $"scale must be between {MinScale} and {FullScale} (got {scale}).");

    public static (int Width, int Height) ScaledSize(WindowRegion region, double scale)
    {
        ArgumentNullException.ThrowIfNull(region);
        return (Scaled(region.Width, scale), Scaled(region.Height, scale));
    }

    /// <summary>
    /// The pixel of the captured region under the center of an image pixel.
    /// Integer arithmetic on the real sizes, not on the scale, so the rounding
    /// of the image size can never push the point out of the region.
    /// </summary>
    public static (int X, int Y) ToWindowPoint(WindowRegion region, int imageWidth, int imageHeight, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(region);
        return (region.X + CenterOf(x, imageWidth, region.Width), region.Y + CenterOf(y, imageHeight, region.Height));
    }

    /// <summary>A new bitmap holding the region of the window image, downscaled.</summary>
    public static Bitmap Render(Bitmap window, WindowRegion region, double scale)
    {
        ArgumentNullException.ThrowIfNull(window);
        (int width, int height) = ScaledSize(region, scale);
        Rectangle source = new(region.X, region.Y, region.Width, region.Height);
        if (width == region.Width && height == region.Height)
        {
            return window.Clone(source, PixelFormat.Format32bppArgb);
        }

        Bitmap image = new(width, height, PixelFormat.Format32bppArgb);
        try
        {
            using Graphics graphics = Graphics.FromImage(image);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using ImageAttributes attributes = new();
            // Without mirroring, the filter blends the border pixels with nothing.
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(
                window,
                new Rectangle(0, 0, width, height),
                source.X,
                source.Y,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel,
                attributes);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static int Scaled(int length, double scale) =>
        Math.Max(1, (int)Math.Round(length * scale, MidpointRounding.AwayFromZero));

    private static int CenterOf(int pixel, int imageLength, int regionLength) =>
        (int)((2L * pixel + 1) * regionLength / (2L * imageLength));
}
