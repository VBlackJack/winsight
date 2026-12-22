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
using FluentAssertions;
using Winsight.Core.Modules.Capture;
using Xunit;

namespace Winsight.Core.Tests;

public sealed class PngOutputTests : IDisposable
{
    // The System process never owns a window: a capture that got past the path check fails on that.
    private const int NoWindowProcessId = 4;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly string _directory =
        Directory.CreateTempSubdirectory("winsight-png-output-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("image.png.bak")]
    [InlineData("noextension")]
    public void A_capture_refuses_a_path_that_is_not_png(string name)
    {
        string path = Path.Combine(_directory, name);

        Action capture = () => new WindowCapture().Capture(NoWindowProcessId, path);

        capture.Should().Throw<InvalidOperationException>().WithMessage("output_path_not_png:*");
        File.Exists(path).Should().BeFalse();
    }

    [Theory]
    [InlineData("not a png at all")]
    [InlineData("short")]
    public void A_capture_refuses_to_overwrite_a_file_that_is_not_a_png(string content)
    {
        string path = Path.Combine(_directory, "keep.PNG");
        File.WriteAllText(path, content);

        Action capture = () => new WindowCapture().Capture(NoWindowProcessId, path);

        capture.Should().Throw<InvalidOperationException>().WithMessage("output_path_not_overwritten:*");
        File.ReadAllText(path).Should().Be(content);
    }

    [Fact]
    public void An_empty_file_and_an_earlier_png_can_be_overwritten()
    {
        string empty = Path.Combine(_directory, "empty.png");
        File.WriteAllBytes(empty, []);
        string earlier = Path.Combine(_directory, "earlier.PnG");
        File.WriteAllBytes(earlier, [.. PngSignature, 1, 2, 3]);

        Action validate = () =>
        {
            PngOutput.Validate(empty);
            PngOutput.Validate(earlier);
            PngOutput.Validate(Path.Combine(_directory, "new.png"));
        };

        validate.Should().NotThrow();
    }

    [Fact]
    public void A_failed_encode_leaves_the_existing_file_whole_and_nothing_else()
    {
        string path = Path.Combine(_directory, "earlier.png");
        byte[] before = [.. PngSignature, 1, 2, 3];
        File.WriteAllBytes(path, before);

        Action write = () => PngOutput.Write(path, stream =>
        {
            stream.WriteByte(0);
            throw new InvalidOperationException("encoder failed");
        });

        write.Should().Throw<InvalidOperationException>();
        File.ReadAllBytes(path).Should().Equal(before);
        Directory.GetFiles(_directory).Should().Equal(path);
    }

    [Fact]
    public void A_written_png_has_the_bytes_a_direct_save_gives()
    {
        using Bitmap bitmap = new(8, 8);
        string direct = Path.Combine(_directory, "direct.png");
        bitmap.Save(direct, System.Drawing.Imaging.ImageFormat.Png);
        string written = Path.Combine(_directory, "sub", "written.png");

        PngOutput.Write(written, stream => bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png));

        File.ReadAllBytes(written).Should().Equal(File.ReadAllBytes(direct));
    }
}
