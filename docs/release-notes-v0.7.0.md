# Winsight v0.7.0 - 2026-12-22

Reliability release driven by a month of field use. Winsight no longer mistakes its own input for a person's, input reaches the window it was meant for or is refused, screenshots can be reduced without losing the ability to click on them, and waits stop when the client does. **Some changes can break an existing setup: read the upgrade notes.**

## Highlights

- **No more self-inflicted `user_active`**: with `WINSIGHT_YIELD_TO_USER_MS` set, Winsight could take the end of its own previous action for a person and refuse the next one. Each real send is now recorded, and when the next action starts, only an input beside a real send stays Winsight's. When a busy window had to be waited for, the presence of a person is checked again before the foreground is taken.
- **Clicks reach their target or are refused**: physical element clicks, scene actions and drags check the window under the point before the pointer moves and again before the button is pressed. A window, dialog, drop-down or menu covering the target gives `point_occluded` instead of a click in the wrong place. When it has to use the keyboard, `type_text` types only while the element's window is in front.
- **Misplaced arguments are no longer ignored**: a tool that acts refuses an argument it does not know, names its path and suggests the closest accepted name. A `dryRun` written in the wrong place used to be dropped and the action really ran.
- **Smaller screenshots you can still click on**: `capture_screenshot` accepts `scale` and `region` and returns a `captureId` for such a reduced image. `click_point`, `hover_point` and `scroll_point` read `x` and `y` as pixels of that image, follow the window if it moved, and refuse with `capture_stale` if it was resized, closed or replaced. The point steps of `run_steps` accept it too, for a capture taken before the batch.
- **Waits that end**: cancelling a request stops the waiting tools and batches. A batch keeps its waits within `maxDurationMs`. `WINSIGHT_MAX_CALL_MS` (off by default) makes the waiting tools answer before a client gives up on them.
- **Failures you can act on**: in text tools and `run_steps`, failures raised by an exception carry a stable `code` and a `cause`. `launch_app`, `close_app` and `select_file_dialog` say what went wrong and which windows are involved. Visual waits report where the window changed.
- **File dialogs without the keyboard first**: `select_file_dialog` works through UI Automation, falls back to the dialog in front, and never types a path into another window.
- **Installer and configuration**: a new optional task makes Winsight wait while a person uses the mouse and keyboard. `--compact` and `--yield-ms` now reach an existing registration, and a Codex `config.toml` keeps its comments and layout. When the entry cannot be added without dropping comments, client configuration fails and the setup log gives the entry to add by hand.

The full list is in the [changelog](https://github.com/VBlackJack/winsight/blob/v0.7.0/CHANGELOG.md).

## Upgrade notes

Breaking changes:

- **Unknown arguments**: a tool that is not read-only fails with `unknown_argument` where it used to ignore the extra argument and run. Read-only tools still run and add a warning. Arguments that differ only by case or by a lossless type (a number sent as text, for example) are converted.
- **`launch_app`**: when a launcher hands off to another process, a new window is bound only if it can be tied to the launched application. Otherwise the call fails with `handoff_unconfirmed`, lists the candidate processes and leaves the session target unchanged: pick one with `set_target` before the next call.
- **Screenshot files**: `outputPath` must end in `.png`, and an existing file that is not a PNG is no longer overwritten.

Behaviour to be aware of:

- `type_text` on an element that only accepts keystrokes refuses with `foreground_changed`, and types nothing, when the element's window is not in front. It used to type anyway. Pass `focusWindow=true`.
- `type_keys` and `send_key_chord` refuse with `focus_unknown` when the focused element cannot be read, unless `allowWebView2Input` is `true`.
- Several error messages changed, and occlusion and out-of-bounds refusals now start with a code. Match on `data.code` when it is present, not on the message text. A failed `select_file_dialog` no longer repeats `filePath`.
- A `screenshot` step of `run_steps` used to ignore `region` and now applies it. A region without a positive size is refused.
- `wait_for_element` with `not_exists` and `wait_any` with `element_not_exists` no longer succeed when the search was ambiguous, out of range, or could not read part of the window. They keep waiting, then fail. `wait_any` refuses an empty locator.
- `diff_ui` answers `inconclusive` instead of `no_change` when a snapshot was partial.
- `replay_steps` with a `processId` refuses a trace that targets several processes ambiguously (`replay_target_ambiguous`).
- `wait_for_user_idle` no longer returns `activity.diagnostics` on success, and shortens it on timeout, unless `includeDiagnostics` is `true`.
- With a process allow-list, `list_windows` and `get_user_activity` leave out the titles of other processes.

After updating, restart **every** MCP client application. A Winsight server from an older version left running in the same session keeps the old way of recognising a person and can still cause false `user_active` refusals.

If a client gives up on requests after a fixed time, set `WINSIGHT_MAX_CALL_MS` below that limit (1000 or more). It covers the waiting tools, `click_and_wait`, `run_steps` and `replay_steps`; it does not shorten `run_verified_steps`, `launch_app`, `close_app` or `select_file_dialog`.

## Known limits

- An input made by a person during a Winsight action, or within 50 ms of it, can be counted as Winsight's.
- A client that gives up without sending a cancellation cannot be detected; only `WINSIGHT_MAX_CALL_MS` helps. An explicit `maxDurationMs` longer than that cap wins.
- Some calls cannot be cancelled and run to their own limit: `launch_app`, `close_app`, `select_file_dialog`, `capture_events`, `observe_counters`, the `hover_element` tool (10 seconds at most), and the hold of `hover_point` (10 seconds at most, also as a batch step).
- `not_exists` cannot succeed while a part of the window stays unreadable.
- The installer's close-on-update behaviour and its new optional task were checked by compiling the setup script and by unit tests of the configuration tool, not by updating a machine with running servers.

## Install

**Recommended for desktop users:** download and run `Winsight-Setup-0.7.0-win-x64.exe`. The English/French wizard installs for the current Windows user without administrator rights and configures supported MCP clients.

For the portable archive, download `winsight-0.7.0-win-x64.zip` and `SHA256SUMS.txt`, verify the SHA-256 hash with `Get-FileHash -Algorithm SHA256`, extract all files into a dedicated directory, and point your MCP client to `winsight-mcp.exe`.

## Validation

- Release build: 0 warnings, 0 errors (`net10.0-windows10.0.19041.0`).
- Unit tests: 1,233 passed, 0 failed (`855` Core, `378` MCP; 2 ONNX real-model integration tests skipped when local model fixtures are absent).
- End-to-end tests on a Windows CI runner: 92 passed on live windows, 1 skipped (the vision-grounding test, without a model).
- MCP smoke check: 71 tools derived from the sources and discovered.
- NuGet audit: no known vulnerable package.

---

[Notes de version en francais](fr/release-notes/v0.7.0.md)
