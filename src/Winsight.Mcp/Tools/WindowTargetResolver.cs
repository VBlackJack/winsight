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
using Winsight.Core.Modules.UiAutomation;

namespace Winsight.Mcp.Tools;

/// <summary>The process behind a call that may name one window by its handle.</summary>
internal static class WindowTargetResolver
{
    /// <summary>
    /// Resolve the process a call acts on. With a handle and no process given or
    /// set, the handle gives it; otherwise the window must belong to it. False
    /// leaves the failure to answer with in <paramref name="refusal"/>.
    /// </summary>
    public static bool TryResolve(
        SessionTarget target,
        int? processId,
        long? windowHandle,
        Func<long, int?> ownerOf,
        out int resolved,
        out OperationResult? refusal)
    {
        refusal = null;
        int? owner = windowHandle is { } handle ? ownerOf(handle) : null;
        int? requested = processId;
        if (windowHandle is { } alone && processId is null && target.ProcessId is null)
        {
            if (owner is null)
            {
                resolved = 0;
                refusal = WindowHandleCheck.Refusal(alone, resolved, owner);
                return false;
            }
            requested = owner;
        }

        if (!target.TryResolveForInput(requested, out resolved, out string error))
        {
            refusal = AgentFailure.TargetRefused(error);
            return false;
        }
        refusal = windowHandle is { } checkedHandle
            ? WindowHandleCheck.Refusal(checkedHandle, resolved, owner)
            : null;
        // The caller named no process: say which one was used and how to name the other.
        if (refusal is not null && processId is null && owner is { } holder)
        {
            refusal = refusal with
            {
                Error = $"{refusal.Error} Process {resolved} is the session target. If this is the window you " +
                        $"mean, pass processId={holder}; otherwise list the windows again.",
            };
        }
        return refusal is null;
    }
}
