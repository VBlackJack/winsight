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
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Winsight.Core.Models;

namespace Winsight.Core.Modules.VisualRegression;

/// <summary>Where two captures of the same area differ.</summary>
[SupportedOSPlatform("windows")]
internal static class ChangedBlocks
{
    private const int BlockSize = 16;
    private const int BytesPerPixel = 4;

    /// <summary>
    /// Bounding box, in window coordinates, of the blocks holding at least one
    /// different pixel; null when there is none. <paramref name="origin"/> is the
    /// captured area. Frames of different sizes differ everywhere.
    /// </summary>
    public static WindowRegion? BoundingBox(Bitmap previous, Bitmap current, WindowRegion origin)
    {
        if (previous.Size != current.Size)
        {
            return new WindowRegion(origin.X, origin.Y, current.Width, current.Height);
        }

        Rectangle whole = new(0, 0, current.Width, current.Height);
        BitmapData first = previous.LockBits(whole, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            BitmapData second = current.LockBits(whole, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                return Scan(first, second, origin);
            }
            finally
            {
                current.UnlockBits(second);
            }
        }
        finally
        {
            previous.UnlockBits(first);
        }
    }

    private static WindowRegion? Scan(BitmapData first, BitmapData second, WindowRegion origin)
    {
        int width = first.Width;
        int height = first.Height;
        byte[] a = new byte[width * BytesPerPixel];
        byte[] b = new byte[a.Length];
        Rectangle box = Rectangle.Empty;
        for (int y = 0; y < height; y++)
        {
            Marshal.Copy(first.Scan0 + y * first.Stride, a, 0, a.Length);
            Marshal.Copy(second.Scan0 + y * second.Stride, b, 0, b.Length);
            for (int x = 0; x < width; x += BlockSize)
            {
                int offset = x * BytesPerPixel;
                int length = Math.Min(BlockSize, width - x) * BytesPerPixel;
                if (!a.AsSpan(offset, length).SequenceEqual(b.AsSpan(offset, length)))
                {
                    int top = y - y % BlockSize;
                    Rectangle block = new(
                        x, top, Math.Min(BlockSize, width - x), Math.Min(BlockSize, height - top));
                    box = box.IsEmpty ? block : Rectangle.Union(box, block);
                }
            }
        }
        return box.IsEmpty ? null : new WindowRegion(origin.X + box.X, origin.Y + box.Y, box.Width, box.Height);
    }
}
