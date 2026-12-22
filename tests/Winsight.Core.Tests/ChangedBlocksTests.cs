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
using Winsight.Core.Modules.VisualRegression;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class ChangedBlocksTests
{
    private static readonly WindowRegion Origin = new(100, 200, 70, 50);

    [Fact]
    public void Identical_frames_have_no_changed_area()
    {
        using Bitmap first = Frame(70, 50);
        using Bitmap second = Frame(70, 50);

        ChangedBlocks.BoundingBox(first, second, Origin).Should().BeNull();
    }

    [Fact]
    public void The_box_covers_every_changed_block_in_window_coordinates()
    {
        using Bitmap first = Frame(70, 50);
        using Bitmap second = Frame(70, 50, new Point(17, 1), new Point(40, 20));

        ChangedBlocks.BoundingBox(first, second, Origin).Should().Be(new WindowRegion(116, 200, 32, 32));
    }

    [Fact]
    public void A_block_cut_by_the_border_is_clipped_to_the_frame()
    {
        using Bitmap first = Frame(70, 50);
        using Bitmap second = Frame(70, 50, new Point(69, 49));

        ChangedBlocks.BoundingBox(first, second, Origin).Should().Be(new WindowRegion(164, 248, 6, 2));
    }

    [Fact]
    public void Frames_of_different_sizes_changed_everywhere()
    {
        using Bitmap first = Frame(70, 50);
        using Bitmap second = Frame(80, 40);

        ChangedBlocks.BoundingBox(first, second, Origin).Should().Be(new WindowRegion(100, 200, 80, 40));
    }

    [Fact]
    public void A_change_wait_reports_where_the_change_is()
    {
        using Bitmap reference = Frame(70, 50);

        OperationResult result = VisualWaiter.RunChange(
            reference, () => Frame(70, 50, new Point(0, 0)), (_, _) => Diff(false),
            new VisualWaitOptions(1000, 100), Origin, new ImmediateClock(),
            TestContext.Current.CancellationToken);

        ((VisualWaitResult)result.Data!).ChangedRegion.Should().Be(new WindowRegion(100, 200, 16, 16));
    }

    [Fact]
    public void A_stable_timeout_names_what_still_changes_and_how_to_leave_it_out()
    {
        using Bitmap first = Frame(70, 50);
        int grabbed = 0;

        OperationResult result = VisualWaiter.RunStable(
            first, () => ++grabbed % 2 == 0 ? Frame(70, 50) : Frame(70, 50, new Point(0, 0)),
            (_, _) => Diff(false), new VisualWaitOptions(300, 100), Origin, new ImmediateClock(),
            TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        ((VisualWaitResult)result.Data!).ChangingRegion.Should().Be(new WindowRegion(100, 200, 16, 16));
        result.Error.Should().Contain("(100, 200, 16x16)").And.Contain("region that excludes it");
    }

    private static Bitmap Frame(int width, int height, params Point[] marks)
    {
        Bitmap bitmap = new(width, height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
        }
        foreach (Point mark in marks)
        {
            bitmap.SetPixel(mark.X, mark.Y, Color.Black);
        }
        return bitmap;
    }

    private static VisualDiffResult Diff(bool passed) =>
        new(passed, 1, 1, 0, null, string.Empty, passed ? "pass" : "fail");

    private sealed class ImmediateClock : IWaitClock
    {
        public long ElapsedMs { get; private set; }

        public void Sleep(int milliseconds) => ElapsedMs += milliseconds;
    }
}
