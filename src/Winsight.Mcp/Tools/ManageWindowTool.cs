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
using Winsight.Core.Modules.Diagnostics;
using Winsight.Core.Modules.UiAutomation;
using Winsight.Mcp.Serialization;

namespace Winsight.Mcp.Tools;

[McpServerToolType]
public static class ManageWindowTool
{
    // Seam: tests stand in for minimizing a window again.
    internal static Func<WindowManager, int, long, OperationResult> MinimizeWindow { get; set; } =
        static (manager, processId, handle) => manager.Apply(processId, WindowAction.Minimize, windowHandle: handle);

    [McpServerTool(Name = "manage_window", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Move, resize, maximize, minimize, restore or activate a top-level window of the target " +
                 "process: the main window by default, the first window whose title contains windowTitle, or " +
                 "windowHandle. activate brings it to the foreground, restoring it when minimized. Coordinates are " +
                 "screen pixels of the window's outer frame. Moving or resizing a maximized or minimized window " +
                 "restores it first. Returns an OperationResult JSON whose data carries the settled state " +
                 "(normal, maximized, minimized), the actual bounds, and matchesRequest=false when the " +
                 "application constrained the request (minimum size, snapping). Use it to check that a layout " +
                 "adapts to a new size, or to make a tab strip overflow.")]
    public static string ManageWindow(
        WindowManager manager,
        SessionTarget target,
        [Description("Action: move, resize, set_bounds, maximize, minimize, restore, or activate.")]
        string action,
        [Description("Left edge in screen pixels, for move and set_bounds.")]
        int? x = null,
        [Description("Top edge in screen pixels, for move and set_bounds.")]
        int? y = null,
        [Description("Outer width in pixels, for resize and set_bounds.")]
        int? width = null,
        [Description("Outer height in pixels, for resize and set_bounds.")]
        int? height = null,
        [Description("Act on the first window whose title contains this text instead of the main window.")]
        string? windowTitle = null,
        [Description("Target process id. Optional, falls back to the session default set by set_target.")]
        int? processId = null,
        [Description("Act on this top-level window of the process (from list_windows). Not with windowTitle.")]
        long? windowHandle = null)
    {
        return ToolSafety.SafeInvoke(() =>
        {
            if (windowHandle is not null && !string.IsNullOrWhiteSpace(windowTitle))
            {
                return Serialize(OperationResult.FailureWith(
                    "Pass windowHandle or windowTitle, not both.",
                    new { code = FailureClassifier.InvalidArgumentsCode }));
            }
            if (!WindowTargetResolver.TryResolve(
                    target, processId, windowHandle, manager.WindowProcessId, out int pid, out OperationResult? refused))
            {
                return Serialize(refused!);
            }
            if (!WindowActionParser.TryParse(action, out WindowAction parsed))
            {
                return Serialize(OperationResult.Failure(
                    $"Unknown action \"{action}\". Accepted values: {WindowActionParser.AcceptedValues}."));
            }
            if (WindowActionParser.ValidateArguments(parsed, x, y, width, height) is { } invalid)
            {
                return Serialize(OperationResult.Failure(invalid));
            }
            if (ToolAccessPolicy.GuardMutation(
                    "manage_window",
                    new { processId = pid, action, x, y, width, height, windowTitle, windowHandle })
                is { } gated)
            {
                return Serialize(gated);
            }
            OperationResult applied = manager.Apply(
                pid, parsed, x, y, width, height, windowTitle, windowHandle, out long? picked);
            return Serialize(CheckShown(manager, pid, parsed, applied, picked));
        });
    }

    // Showing a packaged application tells what its frame holds: a denied one is put away again.
    // A failed action can have restored the window before it failed.
    internal static OperationResult CheckShown(
        WindowManager manager, int processId, WindowAction action, OperationResult applied,
        long? pickedHandle = null)
    {
        // Every action but minimize leaves the window on screen.
        if (action == WindowAction.Minimize ||
            ShownWindow(manager, applied, pickedHandle) is not { } shown ||
            ToolAccessPolicy.RaisedWindowRefusal(processId, shown) is not { } refused)
        {
            return applied;
        }
        if (AgentFailure.OwnerRefusalCode(refused.Error!) is null)
        {
            return applied.Success ? ToolAccessPolicy.FrameUnreadAfterAction(action.ToString(), shown) : applied;
        }
        MinimizeWindow(manager, processId, shown);
        return refused;
    }

    // Nothing is read, nor waited for, about a failed action whose window is still put away.
    private static long? ShownWindow(WindowManager manager, OperationResult applied, long? pickedHandle)
    {
        if (applied.Data is WindowStateResult state)
        {
            return state.WindowHandle;
        }
        return !applied.Success && pickedHandle is { } picked && manager.IsOnScreen(picked) ? picked : null;
    }

    private static string Serialize(OperationResult result) =>
        JsonSerializer.Serialize(result, JsonOptions.Default);
}
