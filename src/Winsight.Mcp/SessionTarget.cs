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

using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Winsight.Mcp.Tools;

namespace Winsight.Mcp;

/// <summary>
/// A bound target. <see cref="WindowHandle"/> and <see cref="Applications"/> are kept only for
/// a window launch_app bound on the shared frame host: that window and the processes it shows.
/// </summary>
internal sealed record TargetEntry(
    int ProcessId,
    DateTime? StartedAtUtc,
    long? WindowHandle = null,
    IReadOnlyList<int>? Applications = null)
{
    /// <summary>
    /// Whether a window belongs to the target. What a frame shows now wins over its handle, which
    /// can be given to another window; the handle alone decides for a frame that shows nothing.
    /// </summary>
    public bool Shows(int processId, long windowHandle)
    {
        if (processId != ProcessId)
        {
            return false;
        }
        if (WindowHandle is null)
        {
            return true;
        }
        if (Applications is { Count: > 0 } &&
            ToolAccessPolicy.HostedInWindow(windowHandle) is { Count: > 0 } shown)
        {
            return shown.Any(Applications.Contains);
        }
        return windowHandle == WindowHandle;
    }
}

/// <summary>
/// Session-scoped default target process and optional named aliases for
/// multi-app workflows. An agent driving one or more applications can bind
/// aliases via <c>set_target(processId, alias)</c> and switch between them with
/// <c>switch_target(alias)</c>. Thread-safe because MCP requests may overlap.
/// </summary>
public sealed partial class SessionTarget
{
    internal const string ReplacedCode = "target_process_replaced";

    internal const string AliasRule = "alias must be 1..32 ASCII letters, digits, underscores or hyphens.";

    private readonly object _gate = new();
    private readonly Dictionary<string, TargetEntry> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<int, DateTime?> _readStartTime;
    private TargetEntry? _default;

    // Why there is no default any more, until another target is chosen.
    private string? _replaced;

    public SessionTarget()
        : this(ReadStartTime)
    {
    }

    internal SessionTarget(Func<int, DateTime?> readStartTime)
    {
        _readStartTime = readStartTime;
    }

    /// <summary>The current default process id, or null when none is set.</summary>
    public int? ProcessId => Current?.ProcessId;

    /// <summary>The default target, or null when none is set or its id went to another process.</summary>
    internal TargetEntry? Current
    {
        get
        {
            lock (_gate)
            {
                return Live();
            }
        }
    }

    /// <summary>Snapshot of named process aliases bound in this session.</summary>
    public IReadOnlyDictionary<string, int> Aliases
    {
        get
        {
            lock (_gate)
            {
                return _aliases.ToDictionary(
                    pair => pair.Key, pair => pair.Value.ProcessId, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>Set the session default target process.</summary>
    public void Set(int processId, string? alias = null)
    {
        if (!TrySet(processId, out string error, alias))
        {
            throw new InvalidOperationException(error);
        }
    }

    /// <summary>Set the session default target process after policy validation, optionally binding an alias.</summary>
    public bool TrySet(int processId, out string error, string? alias = null)
    {
        if (alias is not null && !IsValidAlias(alias))
        {
            error = AliasRule;
            return false;
        }
        return TryStore(processId, null, null, alias, out error);
    }

    internal static bool IsValidAlias(string alias) => AliasPattern().IsMatch(alias);

    /// <summary>Bind one window of a shared host and the processes it shows as the default target.</summary>
    internal bool TrySetWindow(
        int processId, long windowHandle, IReadOnlyList<int> applications, string? alias, out string error) =>
        TryStore(processId, windowHandle, applications, alias, out error);

    /// <summary>Switch the active default target to a previously bound named alias.</summary>
    public bool TrySwitch(string alias, out int processId, out string error)
    {
        processId = 0;
        if (string.IsNullOrWhiteSpace(alias))
        {
            error = "alias is required.";
            return false;
        }

        lock (_gate)
        {
            if (!_aliases.TryGetValue(alias, out TargetEntry? bound))
            {
                string known = _aliases.Count == 0 ? "none" : string.Join(", ", _aliases.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
                error = $"Unknown target alias '{alias}'. Bound aliases: {known}.";
                return false;
            }

            if (IsReplaced(bound))
            {
                _aliases.Remove(alias);
                error = Replaced(bound.ProcessId);
                return false;
            }

            if (!ToolAccessPolicy.TryAuthorizeProcess(bound.ProcessId, out error))
            {
                return false;
            }

            _default = bound;
            _replaced = null;
            processId = bound.ProcessId;
            error = string.Empty;
            return true;
        }
    }

    /// <summary>Drop the default target but keep the named aliases.</summary>
    public void ClearDefault()
    {
        lock (_gate)
        {
            _default = null;
            _replaced = null;
        }
    }

    /// <summary>Drop the default target when the window kept with it is this one.</summary>
    internal void ClearDefaultWindow(long windowHandle)
    {
        lock (_gate)
        {
            if (_default?.WindowHandle == windowHandle)
            {
                _default = null;
            }
        }
    }

    /// <summary>Clear a specific alias, or clear the session default target and all aliases when alias is omitted.</summary>
    public void Clear(string? alias = null)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(alias))
            {
                _aliases.Remove(alias);
                return;
            }

            _default = null;
            _replaced = null;
            _aliases.Clear();
        }
    }

    /// <summary>
    /// Drop what points at a process that was closed: the default target when it
    /// is that process, and the aliases bound to it.
    /// </summary>
    public void Forget(int processId)
    {
        lock (_gate)
        {
            if (_default?.ProcessId == processId)
            {
                _default = null;
            }
            foreach (string alias in _aliases.Where(pair => pair.Value.ProcessId == processId).Select(pair => pair.Key).ToList())
            {
                _aliases.Remove(alias);
            }
        }
    }

    /// <summary>
    /// Same as <see cref="TryResolve"/> for a tool that acts on the process: the
    /// processes hosting this server are refused too.
    /// </summary>
    public bool TryResolveForInput(int? explicitProcessId, out int processId, out string error)
    {
        if (!TryResolve(explicitProcessId, out processId, out error))
        {
            return false;
        }
        if (!ToolAccessPolicy.TryAuthorizeInput(processId, out error))
        {
            processId = 0;
            return false;
        }
        return true;
    }

    /// <summary>
    /// Resolve the effective process id: the explicit one if provided, otherwise
    /// the session default. Returns false with a clear error when neither exists.
    /// </summary>
    public bool TryResolve(int? explicitProcessId, out int processId, out string error)
    {
        if (explicitProcessId is int explicitId)
        {
            if (!ToolAccessPolicy.TryAuthorizeProcess(explicitId, out error))
            {
                processId = 0;
                return false;
            }
            processId = explicitId;
            error = string.Empty;
            return true;
        }

        processId = 0;
        lock (_gate)
        {
            if (Live() is { } current)
            {
                if (!ToolAccessPolicy.TryAuthorizeProcess(current.ProcessId, out error))
                {
                    return false;
                }
                processId = current.ProcessId;
                error = string.Empty;
                return true;
            }
            if (_replaced is { } replaced)
            {
                error = replaced;
                return false;
            }
        }

        error = "No processId given and no session target set. " +
            "Pass processId, or call set_target first to set a default.";
        return false;
    }

    private bool TryStore(
        int processId, long? windowHandle, IReadOnlyList<int>? applications, string? alias, out string error)
    {
        lock (_gate)
        {
            if (!ToolAccessPolicy.TryAuthorizeProcess(processId, out error))
            {
                return false;
            }
            _default = new TargetEntry(processId, _readStartTime(processId), windowHandle, applications);
            _replaced = null;
            if (!string.IsNullOrEmpty(alias))
            {
                _aliases[alias] = _default;
            }
            error = string.Empty;
            return true;
        }
    }

    // Called under the gate.
    private TargetEntry? Live()
    {
        if (_default is { } current && IsReplaced(current))
        {
            _replaced = Replaced(current.ProcessId);
            _default = null;
        }
        return _default;
    }

    // Only two readable start times that differ say so: a process that merely ended is kept.
    private bool IsReplaced(TargetEntry entry) =>
        entry.StartedAtUtc is { } bound && _readStartTime(entry.ProcessId) is { } running && running != bound;

    private static string Replaced(int processId) => string.Create(
        CultureInfo.InvariantCulture,
        $"{ReplacedCode}: the session target process {processId} ended and its id now belongs to another " +
        $"process. Call set_target with the process you mean.");

    private static DateTime? ReadStartTime(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    [GeneratedRegex("\\A[a-zA-Z0-9_-]{1,32}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex AliasPattern();
}
