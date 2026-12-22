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

namespace Winsight.Core.Modules.Capture;

/// <summary>Writes a capture without destroying a file that is not a PNG.</summary>
internal static class PngOutput
{
    public const string NotPngCode = "output_path_not_png";
    public const string NotOverwrittenCode = "output_path_not_overwritten";

    private const string Extension = ".png";
    private const string TemporarySuffix = ".tmp";

    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Refuse a path that is not a .png, or that holds something else than a
    /// PNG: the capture tools run without approval, so they must not be a way to
    /// overwrite an arbitrary file.
    /// </summary>
    public static void Validate(string path)
    {
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{NotPngCode}: outputPath must end with {Extension}.");
        }
        if (!File.Exists(path))
        {
            return;
        }
        using FileStream existing = File.OpenRead(path);
        Span<byte> header = stackalloc byte[Signature.Length];
        int read = existing.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (read > 0 && !header[..read].SequenceEqual(Signature))
        {
            throw new InvalidOperationException(
                $"{NotOverwrittenCode}: outputPath names an existing file that is not a PNG image; " +
                "choose another path.");
        }
    }

    /// <summary>Encode next to the target, then replace it, so a failure leaves the target as it was.</summary>
    public static void Write(string path, Action<Stream> encode)
    {
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + TemporarySuffix;
        try
        {
            using (FileStream stream = File.Create(temporary))
            {
                encode(stream);
            }
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            // Gone after a successful move; still there after a failure.
            File.Delete(temporary);
        }
    }
}
