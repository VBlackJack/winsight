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

using System.Text.Json;
using System.Text.RegularExpressions;
using Winsight.Core.Models;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

/// <summary>
/// Writes one batch into the session memory, so that a caller who cancelled or
/// lost the answer can learn which steps ran. Only actions, labels and failure
/// codes get there. Disposing a batch that reported no end records it as
/// cancelled or failed.
/// </summary>
internal sealed partial class BatchJournal : IDisposable
{
    private readonly SessionMemory _memory;
    private readonly CancellationToken _cancellationToken;
    private readonly long _id;
    private readonly List<LastBatchStep> _steps = new();
    private BatchOutcomeReport? _report;
    private int? _inProgress;

    private BatchJournal(SessionMemory memory, long id, CancellationToken cancellationToken)
    {
        _memory = memory;
        _id = id;
        _cancellationToken = cancellationToken;
    }

    public static BatchJournal Begin(
        SessionMemory memory, string toolName, int? processId, int total, CancellationToken cancellationToken) =>
        new(memory, memory.BeginBatch(toolName, processId, total), cancellationToken);

    /// <summary>Name the step now running, for a way out that reports nothing else.</summary>
    public void Start(int index) => _inProgress = index;

    public void Add(int index, string action, bool success, string? code)
    {
        _steps.Add(new LastBatchStep(index, action, null, success, code));
        _inProgress = null;
    }

    /// <summary>End on a step that could not run.</summary>
    public void Block(int index, string action, string code)
    {
        Add(index, action, false, code);
        Fail(index);
    }

    /// <summary>The code of a verified step that did not verify: <c>data.code</c>, else its status.</summary>
    public static string? CodeOfUnverified(JsonElement result) =>
        CodeOf(result.TryGetProperty("data", out JsonElement data) ? (object?)data : null, null)
        ?? result.GetProperty("status").GetString();

    public void Complete() => End(BatchOutcome.Completed, null, null);

    public void Fail(int index) => End(BatchOutcome.Failed, index, null);

    public void Cancel(int? interruptedAtIndex) => End(BatchOutcome.Cancelled, null, interruptedAtIndex);

    /// <summary>Record a <see cref="BatchResult"/>, complete or partial.</summary>
    public void Record(BatchResult result, int? interruptedAtIndex = null)
    {
        _steps.AddRange(result.Steps.Select(step => new LastBatchStep(
            step.Index, step.Action, step.Label, step.Success,
            step.Success ? null : CodeOf(step.Data, step.Error))));
        string outcome = result switch
        {
            { Cancelled: true } => BatchOutcome.Cancelled,
            { TimedOut: true } => BatchOutcome.TimedOut,
            { ForegroundChanged: true } => BatchOutcome.ForegroundChanged,
            { Success: true } => BatchOutcome.Completed,
            _ => BatchOutcome.Failed,
        };
        End(outcome, result.FailedAtIndex, interruptedAtIndex);
    }

    public void AttachTrace(string tracePath)
    {
        if (_report is null)
        {
            return;
        }
        _report = _report with { TracePath = tracePath };
        _memory.EndBatch(_id, _report);
    }

    public void Dispose()
    {
        if (_report is not null)
        {
            return;
        }
        if (_cancellationToken.IsCancellationRequested)
        {
            Cancel(_inProgress);
        }
        else
        {
            End(BatchOutcome.Failed, _inProgress, null);
        }
    }

    /// <summary>
    /// The failure code of a step: <c>data.code</c>, else the <c>some_code:</c>
    /// prefix of its message. Anything else stays out, as messages quote the screen.
    /// </summary>
    internal static string? CodeOf(object? data, string? error)
    {
        if (data is not null)
        {
            JsonElement element = JsonSerializer.SerializeToElement(data, JsonOptions.Default);
            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty("code", out JsonElement code) &&
                code.ValueKind == JsonValueKind.String &&
                code.GetString() is { } value && Code().IsMatch(value))
            {
                return value;
            }
        }

        Match prefix = CodePrefix().Match(error ?? string.Empty);
        return prefix.Success ? prefix.Groups[1].Value : null;
    }

    private void End(string outcome, int? failedAtIndex, int? interruptedAtIndex)
    {
        _report = new BatchOutcomeReport(
            outcome, _steps.Count(step => step.Success), failedAtIndex, interruptedAtIndex, null, _steps);
        _memory.EndBatch(_id, _report);
    }

    [GeneratedRegex("\\A[a-z0-9_]{1,64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Code();

    [GeneratedRegex("\\A([a-z0-9_]{1,64}):", RegexOptions.CultureInvariant)]
    private static partial Regex CodePrefix();
}
