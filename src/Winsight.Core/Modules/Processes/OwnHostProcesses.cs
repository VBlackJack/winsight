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
using System.Runtime.InteropServices;

namespace Winsight.Core.Modules.Processes;

/// <summary>Whether a process runs, and when it started if that can be read.</summary>
internal readonly record struct ProcessStart(bool Running, DateTime? StartedUtc);

/// <summary>
/// The processes that host this server: its parents up to the shell or the
/// service manager. Input sent to one of them would reach the client that
/// drives this server, for example its permission prompt.
/// </summary>
public sealed class OwnHostProcesses
{
    private static readonly HashSet<string> ChainRoots =
        new(StringComparer.OrdinalIgnoreCase) { "explorer.exe", "services.exe", "svchost.exe" };

    private static readonly Lazy<OwnHostProcesses> Shared = new(Discover);

    private readonly Dictionary<int, DateTime?> _hosts;
    private readonly Func<int, ProcessStart> _readStart;

    private OwnHostProcesses(Dictionary<int, DateTime?> hosts, Func<int, ProcessStart> readStart)
    {
        _hosts = hosts;
        _readStart = readStart;
    }

    /// <summary>The hosts of this server, read once on first use.</summary>
    public static OwnHostProcesses Current => Shared.Value;

    /// <summary>True when at least one host process was found.</summary>
    public bool Any => _hosts.Count > 0;

    /// <summary>
    /// True when <paramref name="processId"/> is a host of this server. A later
    /// process that reuses the id is not; an unreadable start time counts as one.
    /// </summary>
    public bool IsProtected(int processId)
    {
        if (!_hosts.TryGetValue(processId, out DateTime? recorded))
        {
            return false;
        }
        ProcessStart now = _readStart(processId);
        return now.Running && (recorded is null || now.StartedUtc is null || now.StartedUtc == recorded);
    }

    /// <summary>
    /// Walk the parents of <paramref name="serverProcessId"/>, which is not part of
    /// the result. The walk stops at the shell, a service host, a missing parent,
    /// a parent younger than its child (its id was reused) or a cycle.
    /// </summary>
    internal static OwnHostProcesses Walk(
        IReadOnlyList<ProcessTableEntry> entries,
        int serverProcessId,
        int? shellProcessId,
        Func<int, ProcessStart> readStart)
    {
        Dictionary<int, ProcessTableEntry> byId = [];
        foreach (ProcessTableEntry entry in entries)
        {
            byId[entry.ProcessId] = entry;
        }

        Dictionary<int, DateTime?> hosts = [];
        if (byId.TryGetValue(serverProcessId, out ProcessTableEntry? child))
        {
            DateTime? childStarted = readStart(serverProcessId).StartedUtc;
            while (byId.TryGetValue(child.ParentProcessId, out ProcessTableEntry? parent)
                   && parent.ProcessId != serverProcessId
                   && !hosts.ContainsKey(parent.ProcessId)
                   && parent.ProcessId != shellProcessId
                   && !ChainRoots.Contains(parent.Name))
            {
                ProcessStart started = readStart(parent.ProcessId);
                if (!started.Running || started.StartedUtc > childStarted)
                {
                    break;
                }
                hosts[parent.ProcessId] = started.StartedUtc;
                child = parent;
                childStarted = started.StartedUtc ?? childStarted;
            }
        }
        return new OwnHostProcesses(hosts, readStart);
    }

    private static OwnHostProcesses Discover()
    {
        if (!ProcessTable.TrySnapshot(out IReadOnlyList<ProcessTableEntry> entries, out int error))
        {
            Console.Error.WriteLine(
                $"[winsight] own host protection is off: the process list cannot be read (win32Error={error}).");
            entries = [];
        }
        return Walk(entries, Environment.ProcessId, ShellProcessId(), ReadStart);
    }

    private static ProcessStart ReadStart(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return new ProcessStart(true, process.StartTime.ToUniversalTime());
        }
        catch (ArgumentException)
        {
            return new ProcessStart(false, null);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new ProcessStart(true, null);
        }
    }

    private static int? ShellProcessId()
    {
        IntPtr shell = GetShellWindow();
        if (shell == IntPtr.Zero)
        {
            return null;
        }
        _ = GetWindowThreadProcessId(shell, out uint processId);
        return processId == 0 ? null : (int)processId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
