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

using System.Security;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using Winsight.Core.Models;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

/// <summary>
/// Adds the screenshots of a finished batch to its journal, so that seeing them
/// does not cost one more call per file.
/// </summary>
internal static class BatchImages
{
    internal const int MaxInlineImages = 4;

    private const string MediaTypePng = "image/png";

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// The journal first, unchanged. When screenshot steps succeeded, a block
    /// naming the steps shown follows, then their images in step order.
    /// </summary>
    public static CallToolResult ToResult(string journal, BatchResult? batch, bool includeImages)
    {
        CallToolResult result = new() { Content = { new TextContentBlock { Text = journal } } };
        if (!includeImages || batch is null || batch.DryRun)
        {
            return result;
        }

        List<(int Index, string Path)> shots = Shots(batch);
        if (shots.Count == 0)
        {
            return result;
        }

        List<(int Index, byte[] Bytes)> images = ReadLast(shots);
        int omitted = shots.Count - images.Count;
        result.Content.Add(new TextContentBlock
        {
            Text = JsonSerializer.Serialize(
                new
                {
                    inlineImageSteps = images.Select(image => image.Index).ToArray(),
                    imagesOmitted = omitted > 0 ? omitted : (int?)null,
                },
                JsonOptions.Default),
        });
        foreach ((int _, byte[] bytes) in images)
        {
            result.Content.Add(ImageContentBlock.FromBytes(bytes, MediaTypePng));
        }
        return result;
    }

    private static List<(int Index, string Path)> Shots(BatchResult batch)
    {
        List<(int Index, string Path)> shots = [];
        foreach (StepResult step in batch.Steps)
        {
            if (step.Success && step.Data is ScreenshotResult screenshot)
            {
                // The path is the caller's spelling; one file has one full path.
                shots.Add((step.Index, Path.GetFullPath(screenshot.Path)));
            }
        }
        return shots;
    }

    // The latest shots say the most about where the batch ended, so they are kept.
    private static List<(int Index, byte[] Bytes)> ReadLast(List<(int Index, string Path)> shots)
    {
        List<(int Index, byte[] Bytes)> images = [];
        // A file written twice holds only the later shot: the earlier step has no image left.
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        for (int i = shots.Count - 1; i >= 0 && images.Count < MaxInlineImages; i--)
        {
            if (seen.Add(shots[i].Path) && TryReadPng(shots[i].Path) is { } bytes)
            {
                images.Add((shots[i].Index, bytes));
            }
        }
        images.Reverse();
        return images;
    }

    // The input was already sent: an unreadable capture costs its image, never the journal.
    private static byte[]? TryReadPng(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            return bytes.AsSpan().StartsWith(PngSignature) ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or SecurityException)
        {
            Console.Error.WriteLine($"[winsight] screenshot not attached: {ex.Message}");
            return null;
        }
    }
}
