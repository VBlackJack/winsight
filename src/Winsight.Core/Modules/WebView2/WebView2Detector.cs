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
using System.Runtime.Versioning;
using Winsight.Core.Models;
using Winsight.Core.Modules.Processes;

namespace Winsight.Core.Modules.WebView2;

[SupportedOSPlatform("windows")]
public sealed class WebView2Detector
{
    /// <summary>Image name of the processes that render WebView2 content.</summary>
    public const string WebView2ProcessName = "msedgewebview2.exe";

    private readonly ProcessSnapshotSource _snapshot;
    private readonly Func<int, string?> _readCommandLine;
    private readonly Func<Dictionary<int, HashSet<int>>> _readListeners;

    public WebView2Detector()
        : this(ProcessTable.TrySnapshot, ProcessTable.TryReadCommandLine, TcpListenerProcessTable.GetListenerOwnersByPort)
    {
    }

    internal WebView2Detector(
        ProcessSnapshotSource snapshot,
        Func<int, string?> readCommandLine,
        Func<Dictionary<int, HashSet<int>>> readListeners)
    {
        _snapshot = snapshot;
        _readCommandLine = readCommandLine;
        _readListeners = readListeners;
    }

    public IReadOnlyList<WebView2Endpoint> Detect(int hostProcessId)
    {
        Dictionary<int, List<ProcessTableEntry>> processTree = BuildProcessTree();
        Dictionary<int, HashSet<int>> listeningPortOwners = _readListeners();
        IEnumerable<ProcessTableEntry> descendants = EnumerateDescendants(hostProcessId, processTree);

        var endpoints = new List<WebView2Endpoint>();
        foreach (ProcessTableEntry process in descendants)
        {
            if (!string.Equals(process.Name, WebView2ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Read only here: opening every process of the machine would cost for nothing.
            string? commandLine = _readCommandLine(process.ProcessId);
            int? port = WebView2CommandLineParser.TryGetDebuggingPort(commandLine);
            endpoints.Add(new WebView2Endpoint(
                HostProcessId: hostProcessId,
                WebView2ProcessId: process.ProcessId,
                RemoteDebuggingPort: port,
                IsPortListening: IsPortOwnedByProcess(listeningPortOwners, port, process.ProcessId),
                CommandLine: commandLine ?? string.Empty));
        }
        return endpoints;
    }

    /// <summary>
    /// The application showing a WebView2 process: its nearest ancestor that is
    /// not itself a WebView2 process. Null when none is running.
    /// </summary>
    public int? OwnerProcessId(int webViewProcessId)
    {
        if (!_snapshot(out IReadOnlyList<ProcessTableEntry> entries, out int error))
        {
            throw new Win32Exception(error);
        }

        Dictionary<int, ProcessTableEntry> byId = [];
        foreach (ProcessTableEntry entry in entries)
        {
            byId[entry.ProcessId] = entry;
        }

        HashSet<int> visited = [webViewProcessId];
        ProcessTableEntry? current = byId.GetValueOrDefault(webViewProcessId);
        while (current is not null && visited.Add(current.ParentProcessId) &&
               byId.TryGetValue(current.ParentProcessId, out current))
        {
            if (!string.Equals(current.Name, WebView2ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                return current.ProcessId;
            }
        }
        return null;
    }

    private static bool IsPortOwnedByProcess(
        Dictionary<int, HashSet<int>> listeningPortOwners,
        int? port,
        int processId) =>
        port is int value &&
        listeningPortOwners.TryGetValue(value, out HashSet<int>? owners) &&
        owners.Contains(processId);

    private Dictionary<int, List<ProcessTableEntry>> BuildProcessTree()
    {
        if (!_snapshot(out IReadOnlyList<ProcessTableEntry> entries, out int error))
        {
            throw new Win32Exception(error);
        }

        Dictionary<int, List<ProcessTableEntry>> byParent = [];
        foreach (ProcessTableEntry entry in entries)
        {
            if (!byParent.TryGetValue(entry.ParentProcessId, out List<ProcessTableEntry>? list))
            {
                list = [];
                byParent[entry.ParentProcessId] = list;
            }
            list.Add(entry);
        }
        return byParent;
    }

    private static IEnumerable<ProcessTableEntry> EnumerateDescendants(
        int rootProcessId,
        Dictionary<int, List<ProcessTableEntry>> processTree)
    {
        var visited = new HashSet<int> { rootProcessId };
        var queue = new Queue<int>();
        queue.Enqueue(rootProcessId);

        while (queue.Count > 0)
        {
            var parentId = queue.Dequeue();
            if (!processTree.TryGetValue(parentId, out List<ProcessTableEntry>? children))
            {
                continue;
            }
            foreach (ProcessTableEntry child in children)
            {
                if (!visited.Add(child.ProcessId))
                {
                    continue;
                }
                yield return child;
                queue.Enqueue(child.ProcessId);
            }
        }
    }
}
