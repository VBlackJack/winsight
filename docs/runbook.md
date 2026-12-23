# Winsight UIA Runbook

*[Version française](fr/runbook.md)*

## Preferred AI Loop

Use the verified tools first:

1. When the target is unknown, `observe_desktop`. Then `launch_app`, by `path`
   or by installed name with `app`, or `list_windows` then `set_target`.
2. `observe_scene` to get expiring target references, windows, states and
   supported actions; `format="compact"` to read a whole window.
3. `act_verified` with an explicit postcondition, with `dryRun=true` to preview,
   then with `dryRun=false`.
4. Observe again after every dispatch. Never repeat a `dispatched_unconfirmed`
   action blindly.
5. `run_verified_steps` for several steps in one call. After a cancelled or lost
   batch, read `memory.lastBatch` in `get_agent_state` before running it again:
   the input of the interrupted step may already have been sent.
6. `save_app_profile` and `run_app_profile` for a workflow to reuse.

To script a scenario instead: `observe`, `plan_steps` with the user goal, then
`run_steps` with `dryRun=true` before `dryRun=false`, and `repair_locator` when an
element is not found or a locator is ambiguous.

`get_winsight_guide` returns the preferred loop and the recovery rules through MCP.
Use it when an agent needs to recover without external documentation in context.

`plan_steps` is intentionally conservative for selection controls. If the goal
looks like "select" or the best candidate is a combo/list/tab, the draft clicks
the candidate and sets `requiresReview=true`; observe the opened options, then
use `select_item` or a `run_steps` `select` step with an explicit `itemName`.

## Shared Desktop

The screen may be in use by a person or by another agent session.

1. `get_user_activity` before taking the mouse or keyboard; `humanIdleMs` is the
   time since the last human input, Winsight's own input excluded,
   `sessionLockSource` (`wts`, `input_desktop`, `unknown`) confirms how
   `sessionLocked` was determined, and `diagnostics` reports `inputKind`,
   `cursorMoved`, `inputHookActive`, `inputHookWarning`, and `recentInputs`.
2. After `user_active` or `foreground_changed`, call `wait_for_user_idle` with a
   real timeout (for example `idleMs=3000`, `timeoutMs=30000`), then
   `observe_scene` before acting. With `WINSIGHT_YIELD_TO_USER_MS` set, do not
   call it before each action; without it, call it once before the first action.
3. Keep `run_steps stopOnForegroundChange=true` (the default): a batch stops with
   `foreground_changed` before touching the screen again when someone takes the
   foreground.
4. Set `WINSIGHT_YIELD_TO_USER_MS` (for example `5000`) in the server
   environment to make every screen-changing tool fail with `user_active` while
   a person is active. Only `backgroundOnly=true` actions still run: they send no
   mouse or keyboard input and do not take the focus.
5. If phantom input keeps resetting `humanIdleMs`, set `WINSIGHT_INPUT_HOOK=1`
   in the server environment to distinguish real hardware input from
   `other_injected` input via `LLMHF_INJECTED` / `LLKHF_INJECTED`. If Windows
   silently removes the hook (for example after `LowLevelHooksTimeout`),
   `diagnostics.inputHookActive` becomes `false` and
   `diagnostics.inputHookWarning` surfaces the cause. On hosts with a USB mouse
   jiggler, set `WINSIGHT_IGNORE_PERIODIC_MICRO_MOVES=1` (and optionally
   `WINSIGHT_PERIODIC_MICRO_MOVE_MAX_PX`, default `15`, and
   `WINSIGHT_PERIODIC_MICRO_MOVE_TOLERANCE_PCT`, default `25`) so periodic small
   mouse-only moves are classified as `periodic_micro_move` and do not reset
   `humanIdleMs`. A lightweight background sampler (`WINSIGHT_ACTIVITY_SAMPLE_MS`,
   default `250` ms, `0` disables) feeds the detector and `recentInputs` between
   tool calls. While `sessionLocked` is `true`, all UI input tools refuse with
   `session_locked` while read-only tools keep working. For a logged
   per-session bypass of `user_active` only, never of `session_locked`, the human
   can set `WINSIGHT_YIELD_OVERRIDE=1` in host configuration (never via a tool
   argument).
6. To capture floating menus, dropdowns, or tooltips over a window, pass
   `captureSource="screen"` to `capture_screenshot`, `capture_scene`, or
   `observe(includeScreenshot=true)` (always refused when the window is hidden or
   minimized; refused when another process occludes it unless `allowOccluded=true`). To bound UIA tree walks on very large
   applications, set `WINSIGHT_SCENE_TRAVERSAL_BUDGET_MS` (default `5000` ms);
   when hit, `observe_scene`, `inspect_ui_tree`, `describe_ui`, `snapshot_ui` and
   `diff_ui` return `truncated=true` with `truncationReason="time_budget"`, and
   `diff_ui` answers `inconclusive` instead of `no_change`.

For GPU-drawn UIs without an automation tree (iced, winit, egui), click with
`click_point focusWindow=true`. The pointer rests on the point before the press
(`settleMs`, default 150 ms); raise it if the application renders slower. Type
with `type_keys`, synchronize with `wait_visual_change` and `wait_visual_stable`
steps instead of sleeping, and check text with `read_text_visually` or an
`assert` step with operator `text_visible`.

After rebuilding Winsight, restart the client session. A running session keeps
the server process it started with, and its tool list, until it reconnects.
`get_winsight_guide` shows it: `server.registeredTools` is what this session can
call, and `server.newerBuildAvailable` is true when `tools\run-mcp.ps1` started
it from an output that has been rebuilt since. A tool named in the docs but
absent from `registeredTools` means the same thing.

## Stop and resume

1. To stop every action of every Winsight server of the user account, pick "Stop
   Winsight" in the Start menu (added by the installer), or run
   `winsight-mcp.exe --stop` with its full path. It is not on the PATH. After the
   installer:
   `& "$env:LOCALAPPDATA\Programs\Winsight\winsight-mcp.exe" --stop`. With the
   portable archive, it is the same file in the folder where you extracted it.
2. Reads and waits keep working. Text being typed stops between two characters;
   a drag in progress is cancelled before the drop.
3. To let actions run again, pick "Resume Winsight", or run the same
   `winsight-mcp.exe` with `--resume`. No tool or restart does it.

## Refusals and unexpected results

| Code | What to do |
| ---- | ---------- |
| `stopped_by_user` | Do not retry. Tell the person and wait for them to resume. |
| `policy_denied` | The deny list or an allow list excludes this target. Tell the person; do not use another tool to get around it. |
| `own_host_protected` | The target is the application that hosts the server. Work on another application, or ask the person to set `WINSIGHT_ALLOW_OWN_HOST=1` and restart the client. |
| `target_disabled` | Nothing was sent. `wait_for_element` until it is enabled, then `observe_scene`. |
| `process_exited` | The application ended after the action. Check `evidence.exitCode`, then `list_windows` or `launch_app`. Do not repeat the action. |
| `window_renamed` | The window still exists under another title. `observe_scene`, then check with the new title. |
| `expect_window_not_observed` | The expectation names a window that was not observed. Use a title from `data.windows`, or observe again. Nothing was sent. |
| `app_not_found` | Nothing was started. Call `launch_app` again with the exact `appId` of one of `data.candidates`, or use `path`. |
| `app_ambiguous` | Nothing was started. Pick one of `data.candidates` by its `appId`. With an empty list, do not retry with this name. |
| `activation_unconfirmed` | The application may still start. Do not call `launch_app` again at once; check with `list_windows`. |
| `desktop_changed` | Windows kept moving while the screen was copied. Call `observe_desktop` again. |
| `capture_point_unowned` | Nothing was sent. The message says which case it is. A drawn window of another process: pass `data.processId` with the same `captureId`. A window that gave no pixels: wait and call `observe_desktop` again, or target it and use `capture_screenshot` with `captureSource="screen"`. A window Windows stretches (`retryable: false`): waiting does not help, target it and use `capture_screenshot` with `captureSource="screen"`. A masked window or an empty pixel: `set_target` the process to act on and call `observe_desktop` again. |
| `background_unsupported` | Nothing was sent. Call the same tool without `backgroundOnly`, which takes the focus, pointer or keyboard. |
| `shared_host_process` | The process (`ApplicationFrameHost`, `explorer`) shows other applications too. Close one window with `close_app(windowHandle)`, from `list_windows` or `data.suggestedArgs`. |
| `frame_content_unknown` | With a deny list set, the packaged application in the window could not be read. Restore the window if it is minimized, observe, then retry. |
| `target_process_replaced` | The target's process ended and its id was reused. `set_target` again. |

## Known limits

- A window that Windows stretches to the scale of its monitor is flat in the
  picture composed by `observe_desktop`. Use `observe_scene`, or
  `capture_screenshot` with `captureSource="screen"`.
- While a deny list is set, a minimized packaged application must be restored
  before `close_app` can close it.
- Programs running as administrator are out of reach from a normal session, as
  are the lock screen and UAC prompts.

## Drive UIA Through MCP

Do not script UIA by nesting ad-hoc PowerShell inside an agent session.
Use the Winsight MCP server instead. Nested PowerShell UIA scripts hide
failures behind process boundaries, race desktop focus, and bypass the
tool boundary that converts COM/UIA failures into recoverable
`OperationResult` JSON.

For low-level debugging, use `inspect_ui_tree` to discover locators, then drive
the target with the MCP tools:

```json
{
  "tool": "send_key_chord",
  "arguments": {
    "processId": 14820,
    "chord": "Ctrl+Shift+N",
    "windowTitle": "Winsight Sample"
  }
}
```

```json
{
  "tool": "type_text",
  "arguments": {
    "processId": 14820,
    "automationId": "NoteInput",
    "text": "hello from UIA",
    "windowTitle": "Note",
    "focusWindow": true
  }
}
```

```json
{
  "tool": "wait_for_element",
  "arguments": {
    "processId": 14820,
    "automationId": "NoteInput",
    "condition": "value_equals",
    "expectedValue": "hello from UIA",
    "windowTitle": "Note"
  }
}
```

```json
{
  "tool": "wait_for_element",
  "arguments": {
    "processId": 14820,
    "automationId": "CountLabel",
    "condition": "stable_for",
    "stableForMs": 350,
    "pollIntervalMs": 50
  }
}
```

```json
{
  "tool": "hover_element",
  "arguments": {
    "processId": 14820,
    "automationId": "IncrementButton",
    "expectedTooltipText": "Increment counter by one"
  }
}
```

For WPF controls where the parent `Name` is a view-model type name and
the visible label is inside a child element, use `descendantText` with a
normal narrowing criterion:

```json
{
  "tool": "get_element_state",
  "arguments": {
    "processId": 14820,
    "controlType": "Button",
    "descendantText": "Semantic Child Label"
  }
}
```

## Safety audit regression and vision gates

For end-user installation, use `Winsight-Setup-<version>-win-x64.exe` and the
English/French guide in `docs/installation.html`. The setup runs per user.
For packaging, install Inno Setup 6.3 or later and run `tools/build-setup.ps1` from Windows
PowerShell 5.1 or later. Use a fresh `-OutputDirectory` for each build. Output
includes the setup EXE, portable ZIP, `BUILD-COMMIT.txt` and `SHA256SUMS.txt`.
`tools/test-setup-update.ps1 -PayloadDirectory <OutputDirectory>\winsight-<version>-win-x64`
then installs a test copy from the folder just built and updates it while servers are
running. It has its own identity and touches neither the real installation nor the
client settings.

Client configuration locations:

| Client | User configuration |
|---|---|
| Codex | `%USERPROFILE%\.codex\config.toml` (or `CODEX_HOME`) |
| Claude Desktop | `%APPDATA%\Claude\claude_desktop_config.json` |
| Claude Code | `%USERPROFILE%\.claude.json` (or `CLAUDE_CONFIG_DIR`) |
| Gemini CLI | `%USERPROFILE%\.gemini\settings.json` (or `%GEMINI_CLI_HOME%\.gemini\settings.json`) |

Setup preserves other server entries and client settings, but may normalize
formatting. Close clients before changes. It validates all selected files before
writing, saves sibling backups and records successful paths for uninstall.
Registration failure is reported in the wizard and returns exit code 3 in silent
mode; logs are under `%LOCALAPPDATA%\Winsight\logs`. A conflicting Winsight
registration must be removed in the client before retrying. Uninstall acts after
confirmation, refuses configuration errors and preserves entries repointed elsewhere.

An update closes the running Winsight servers of the folder being updated, and none
can start again until the files are replaced: a client that tries gets an error, so
restart it afterwards. If a server cannot be closed, for example one started as
administrator, setup changes no file and says so; in silent mode it returns exit
code 7. `/NOCLOSEAPPLICATIONS` closes nothing and gives the same refusal while a
server runs. For an unattended update, pass `/VERYSILENT /SUPPRESSMSGBOXES`. If
another program holds a Winsight file during the copy, setup asks to close it; with
`/SUPPRESSMSGBOXES` it stops with exit code 5. After any interrupted copy,
`winsight-mcp.exe` is missing: run setup again.

Uninstalling while servers are running cleans the client
configurations but leaves the files in use behind, and the servers keep running:
close the clients first.

Configuration formats were checked against the official
[Codex documentation](https://developers.openai.com/codex/mcp),
[Claude Code documentation](https://code.claude.com/docs/en/mcp),
[Claude Desktop setup](https://modelcontextprotocol.io/docs/develop/connect-local-servers)
and [Gemini CLI documentation](https://geminicli.com/docs/tools/mcp-server/).

Run `dotnet test Winsight.slnx -c Release` on an interactive Windows desktop.
`FieldReportScenarioTests` cover the 0.5.0 field-report fixes on live windows
(screen-capture border mask, OCR language fallback, title withholding, strict
`actionableOnly`, `region_uniform`).
`AuditSafetyRegressionTests` and `AuditSafetyScenarioTests` cover process policy,
non-forced closure, dry-run baselines, trace failures, unique artifacts, occlusion,
and stale visual captures. The sample's `--refuse-close` flag is a test fixture
that cancels closing; cleanup explicitly terminates only test-owned processes.

When active MCP hosts lock the normal outputs, build and test with the same
`--artifacts-path` directory. Set `WINSIGHT_SAMPLE_APP_PATH` to the freshly built
`SampleWpfApp.exe` in that directory so E2E exercises the matching sample.

Real vision integration tests carry `Category=Vision`. Without their fixtures,
they report **Skipped**, never **Passed**. To validate the model, provision:

- `WINSIGHT_VISION_ONNX_PATH`: exported local model directory.
- `WINSIGHT_VISION_TEST_IMAGE`: reference screenshot.
- `WINSIGHT_VISION_REF_DIR`: reference processor output, including `pixel_values.f32`.

Then run `dotnet test Winsight.slnx -c Release --filter Category=Vision --logger trx`.
Accept this model gate only when all three selected tests pass with zero skips.
The ordinary CI run retains TRX artifacts even when green so absent fixtures
remain visible. Stub-grounder safety tests do not establish model precision.

`find_element_visually` retains the captured HWND, owning PID, and rectangle.
A moved, resized, disabled, hidden, or destroyed window requires a new capture.
A refused click returns `success: false` with both grounding and click details.
Use `windowTitle` to select the intended main window or modal explicitly.
`act_and_observe` rejects conflicting outer and step process IDs.

Trace and replay writes are best effort: storage failure preserves the original
tool outcome, and an unavailable replay has no `tracePath`. Screenshot filenames
include a unique suffix so rapid batch captures do not overwrite each other.

## Known hosts that reject synthetic input

Some Windows host applications cause Windows to reject synthetic Win32 pointer
moves (`SendInput` and `SetCursorPos`, where `SetCursorPos` returns `FALSE`
with `GetLastError() == 0`) while a powered-on VM is shown in the foreground
window, regardless of how it became foreground or whether the cursor is inside
or outside that window, even at matching Medium integrity levels.

The host list is configured via `WINSIGHT_SYNTHETIC_INPUT_REJECTING_HOSTS`
(comma-separated process names without `.exe`, default
`vmware,vmware-vmx,vmplayer`; set to an empty value to disable the default
list).

| Process | Observed behavior | Recommended workarounds |
|---|---|---|
| `vmware`, `vmware-vmx`, `vmplayer` (VMware Workstation / Player) | While a powered-on VM is shown in the active tab of the foreground window, all synthetic pointer moves fail (`SetCursorPos` returns `FALSE`, `err=0`) and pointer tools report `foreground_rejects_synthetic_input`. VMware host UI with no running VM in the active tab accepts synthetic input. No known VMware preference fixes the running-VM case. Keyboard tools (`send_key_chord`, `type_keys`, `type_text` fallback) still dispatch normally and attach a `foreground_may_reject_synthetic_input` warning. | Switch to another tab (without a running VM) or bring another window to the foreground. Use UI Automation patterns (`click_element`, `select_item`, `act_verified` with UIA actions) for VMware host UI, and `vmsight` for guest VM input. |

Use `diagnose_pointer` to compare all four pointer move methods against the
current foreground window, `ClipCursor`, `GetCursorInfo`, and process input
context.

