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
using FluentAssertions;
using Winsight.Core.Models;
using Winsight.Core.Modules.Capture;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class CaptureImageTests
{
    [Theory]
    [InlineData(0.1)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void A_scale_between_one_tenth_and_one_is_accepted(double scale) =>
        CaptureImage.ValidateScale(scale).Should().BeNull();

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.09)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void A_scale_outside_the_range_is_refused(double scale) =>
        CaptureImage.ValidateScale(scale).Should().Contain("scale");

    [Theory]
    [InlineData(801, 601, 0.5, 401, 301)]
    [InlineData(333, 111, 0.6, 200, 67)]
    [InlineData(3, 3, 0.1, 1, 1)]
    public void The_image_size_is_the_rounded_scaled_size(
        int width, int height, double scale, int expectedWidth, int expectedHeight) =>
        CaptureImage.ScaledSize(new WindowRegion(0, 0, width, height), scale)
            .Should().Be((expectedWidth, expectedHeight));

    [Theory]
    [InlineData(0, 0, 11, 21)]
    [InlineData(199, 0, 409, 21)]
    [InlineData(0, 99, 11, 219)]
    [InlineData(199, 99, 409, 219)]
    public void An_image_corner_maps_to_the_center_of_its_pixel(int x, int y, int windowX, int windowY)
    {
        // A 400x200 region at (10, 20) shown as a 200x100 image.
        CaptureImage.ToWindowPoint(new WindowRegion(10, 20, 400, 200), 200, 100, x, y)
            .Should().Be((windowX, windowY));
    }

    [Theory]
    [InlineData(7, 5, 301, 199, 0.1)]
    [InlineData(0, 0, 333, 111, 0.6)]
    [InlineData(1, 1, 3, 3, 0.1)]
    [InlineData(5, 9, 1, 1, 1.0)]
    [InlineData(0, 0, 1919, 1079, 0.55)]
    public void Every_image_corner_stays_inside_the_region_whatever_the_rounding(
        int left, int top, int width, int height, double scale)
    {
        WindowRegion region = new(left, top, width, height);
        (int imageWidth, int imageHeight) = CaptureImage.ScaledSize(region, scale);

        foreach (int x in new[] { 0, imageWidth - 1 })
        {
            foreach (int y in new[] { 0, imageHeight - 1 })
            {
                (int windowX, int windowY) = CaptureImage.ToWindowPoint(region, imageWidth, imageHeight, x, y);
                windowX.Should().BeInRange(left, left + width - 1);
                windowY.Should().BeInRange(top, top + height - 1);
            }
        }
    }

    [Fact]
    public void A_region_at_the_border_is_cropped_exactly()
    {
        using Bitmap window = Solid(40, 30, Color.Black);
        window.SetPixel(39, 29, Color.Red);
        window.SetPixel(30, 20, Color.Lime);

        using Bitmap image = CaptureImage.Render(window, new WindowRegion(30, 20, 10, 10), CaptureImage.FullScale);

        image.Size.Should().Be(new Size(10, 10));
        image.GetPixel(0, 0).ToArgb().Should().Be(Color.Lime.ToArgb());
        image.GetPixel(9, 9).ToArgb().Should().Be(Color.Red.ToArgb());
    }

    [Fact]
    public void Downscaling_keeps_the_picture_up_to_its_edges()
    {
        using Bitmap window = Solid(100, 60, Color.White);

        using Bitmap image = CaptureImage.Render(window, new WindowRegion(0, 0, 100, 60), 0.5);

        image.Size.Should().Be(new Size(50, 30));
        image.GetPixel(0, 0).ToArgb().Should().Be(Color.White.ToArgb());
        image.GetPixel(49, 29).ToArgb().Should().Be(Color.White.ToArgb());
    }

    private static Bitmap Solid(int width, int height, Color color)
    {
        Bitmap bitmap = new(width, height, PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.Clear(color);
        return bitmap;
    }
}
