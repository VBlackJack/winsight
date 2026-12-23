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

/// <summary>Keeps the texts that steps type, so that a saved profile leaves out a step quoting them.</summary>
internal static class TypedSteps
{
    private static readonly string[] TypingActions = ["type", "type_keys"];

    public static void Remember(SessionMemory? memory, IEnumerable<BatchStep> steps, int? defaultProcessId)
    {
        foreach (BatchStep step in steps)
        {
            if (step.Text is { } text &&
                (step.ProcessId ?? defaultProcessId) is int processId &&
                TypingActions.Contains(step.Action?.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                memory?.RememberTypedText(processId, text);
            }
        }
    }
}
