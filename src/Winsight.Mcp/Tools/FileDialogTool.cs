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
using System.Text.Json;
using ModelContextProtocol.Server;
using Winsight.Core.Models;
using Winsight.Core.Modules.FileDialog;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

[McpServerToolType]
public static class FileDialogTool
{
    private const int DefaultCloseTimeoutMs = 5000;
    private const int MaxCloseTimeoutMs = 30000;
    private const int MaxFilePathLength = 32767;

    [McpServerTool(Name = "select_file_dialog", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Enter a path in the target's open Windows Open/Save/folder dialog (#32770) and confirm it. " +
                 "Tries without taking focus first, then in the foreground (result 'method'). If the dialog stays open, " +
                 "the failure lists the process windows (overwrite question, invalid path) and the current value.")]
    public static string SelectFileDialog(
        WindowDiscovery discovery,
        SessionTarget target,
        [Description("Full path (or filename) to enter into the Open/Save dialog.")]
        string filePath,
        [Description("Optional dialog window title substring (e.g. 'Open', 'Save As', 'Ouvrir'). Omit to auto-detect the open #32770 or modal dialog.")]
        string? dialogTitle = null,
        [Description("Milliseconds to wait for the dialog to close after each confirm (1..30000, default 5000).")]
        int timeoutMs = DefaultCloseTimeoutMs,
        [Description("Target process id. Optional; falls back to set_target.")]
        int? processId = null)
        => ToolSafety.SafeInvoke(() =>
        {
            if (!target.TryResolveForInput(processId, out int pid, out string targetError))
            {
                return Serialize(AgentFailure.TargetRefused(targetError, () => AgentFailure.Repairable(
                    "missing_target", targetError, "target_resolution", "set_target",
                    new { processId = "<target process id>" })));
            }
            if (string.IsNullOrWhiteSpace(filePath) || filePath.Length > MaxFilePathLength || filePath.Any(char.IsControl))
            {
                return Serialize(OperationResult.Failure($"filePath must be 1..{MaxFilePathLength} characters without control characters."));
            }
            if (timeoutMs is < 1 or > MaxCloseTimeoutMs)
            {
                return Serialize(OperationResult.Failure($"timeoutMs must be 1..{MaxCloseTimeoutMs}."));
            }

            if (ToolAccessPolicy.GuardMutation("select_file_dialog", new { processId = pid, filePath, dialogTitle }) is { } gated)
            {
                return Serialize(gated);
            }

            using FileDialogSelector selector = new(discovery);
            OperationResult result = selector.Select(pid, filePath, dialogTitle, timeoutMs);
            if (result.Data is FileDialogFailure { Code: FileDialogSelector.DialogNotFoundCode })
            {
                return Serialize(AgentFailure.Repairable(
                    FileDialogSelector.DialogNotFoundCode,
                    result.Error!,
                    cause: "window_resolution",
                    suggestedTool: "list_windows",
                    suggestedArgs: new { processId = pid }));
            }
            return Serialize(result);
        });

    internal static WindowDescriptor? PickDialog(IReadOnlyList<WindowDescriptor> windows, string? dialogTitle) =>
        FileDialogSelector.PickDialog(windows, dialogTitle);

    private static string Serialize(object value) => JsonSerializer.Serialize(value, JsonOptions.Default);
}
