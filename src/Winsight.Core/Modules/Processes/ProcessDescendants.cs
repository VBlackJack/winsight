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

using System.ComponentModel;
using System.Diagnostics;

namespace Winsight.Core.Modules.Processes;

/// <summary>The processes a process started, directly or not.</summary>
public static class ProcessDescendants
{
    /// <summary>
    /// The descendants of <paramref name="rootProcessId"/> in one snapshot, or null
    /// when the process list cannot be read.
    /// </summary>
    public static IReadOnlyList<int>? TryList(int rootProcessId) =>
        ProcessTable.TrySnapshot(out IReadOnlyList<ProcessTableEntry> entries, out _)
            ? Walk(entries, rootProcessId, ReadStartedUtc)
            : null;

    /// <summary>
    /// A child counts only if it did not start before its parent: an older one kept
    /// the id of a parent that exited. An unreadable start time counts.
    /// </summary>
    internal static IReadOnlyList<int> Walk(
        IReadOnlyList<ProcessTableEntry> entries, int rootProcessId, Func<int, DateTime?> startedUtc)
    {
        ILookup<int, int> children = entries.ToLookup(entry => entry.ParentProcessId, entry => entry.ProcessId);
        HashSet<int> visited = [rootProcessId];
        Queue<int> parents = new([rootProcessId]);
        List<int> found = [];
        while (parents.TryDequeue(out int parent))
        {
            DateTime? parentStarted = startedUtc(parent);
            foreach (int child in children[parent])
            {
                if (startedUtc(child) < parentStarted || !visited.Add(child))
                {
                    continue;
                }
                found.Add(child);
                parents.Enqueue(child);
            }
        }
        return found;
    }

    private static DateTime? ReadStartedUtc(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }
}
