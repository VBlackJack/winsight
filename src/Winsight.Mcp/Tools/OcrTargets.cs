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

using Winsight.Core.Models;

namespace Winsight.Mcp.Tools;

/// <summary>Turns recognized lines into clickable targets of the window that was really read.</summary>
internal static class OcrTargets
{
    /// <summary>
    /// No target when the read does not say which window it captured, or when
    /// that window is not one of the scene: its coordinates could not be trusted.
    /// </summary>
    public static IReadOnlyList<SceneElement> From(VisualTextResult result, IReadOnlyList<WindowDescriptor> windows)
    {
        if (result.Window is not { } window || !windows.Any(w => w.WindowHandle == window.Handle)) return [];
        List<SceneElement> targets = new();
        foreach (VisualTextLine line in result.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text) || line.Bounds.Width <= 0 || line.Bounds.Height <= 0) continue;
            targets.Add(new SceneElement(
                "t" + (targets.Count + 1),
                "ocr",
                "ocr_text",
                line.Text,
                null,
                true,
                true,
                false,
                null,
                new WindowBounds(window.Bounds.Left + line.Bounds.X, window.Bounds.Top + line.Bounds.Y, line.Bounds.Width, line.Bounds.Height),
                ["activate", "right_click", "double_click"],
                window,
                new ElementLocator(),
                $"ocr:{window.Handle}:{line.Bounds.X},{line.Bounds.Y},{line.Bounds.Width},{line.Bounds.Height}"));
        }
        return targets;
    }
}
