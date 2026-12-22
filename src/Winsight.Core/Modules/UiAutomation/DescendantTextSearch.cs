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

namespace Winsight.Core.Modules.UiAutomation;

/// <summary>
/// Finds the text of a descendantText locator below one candidate element. The
/// search stops at the first hit and keeps nothing, so only the node limit can
/// leave it unfinished: a large window can still prove a text absent.
/// </summary>
internal static class DescendantTextSearch
{
    /// <summary>
    /// The first text below <paramref name="root"/> containing <paramref name="wanted"/>,
    /// or null. <paramref name="truncated"/> is called when nodes were left unread.
    /// </summary>
    public static string? Find<T>(
        T root,
        Func<T, IReadOnlyList<T>> children,
        Func<T, IEnumerable<string?>> texts,
        string wanted,
        int maxDepth,
        int maxNodes,
        Action truncated)
    {
        Queue<(T Element, int Depth)> queue = new();
        foreach (T child in children(root))
        {
            queue.Enqueue((child, 1));
        }
        int visited = 0;
        while (queue.Count > 0)
        {
            if (++visited > maxNodes)
            {
                truncated();
                break;
            }
            (T current, int depth) = queue.Dequeue();
            foreach (string? text in texts(current))
            {
                if (text is not null && text.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return text;
                }
            }
            if (depth < maxDepth)
            {
                foreach (T child in children(current))
                {
                    queue.Enqueue((child, depth + 1));
                }
            }
        }
        return null;
    }
}
