# Winsight v0.9.0 - 2026-12-23

An agent can now see the whole desktop, start an application by its name and work in the background, while the owner of the machine decides what stays out of reach and can stop everything at once.

## Highlights

- **See the whole desktop**: the new tool `observe_desktop` lists the monitors and the windows on them, and says which ones are minimized or covered by another window. With `includeImage=true` it adds one picture of a monitor. By default only the windows of the application being driven are drawn; the others stay grey. The agent can ask for them, unless you set `WINSIGHT_DESKTOP_CAPTURE=masked` (or `off`, which forbids any image). A point seen in this picture can be clicked directly.
- **Start an application by its name**: `launch_app(app="Calculator")` finds an installed application by the name the Start menu shows, in the language of your Windows, Microsoft Store applications included. When several match, or none, it starts nothing. It lists the matches, or the entries containing your text, if any (10 at most).
- **Handle several windows**: `manage_window` can bring one given window to the front, and `close_app` can close one window and leave the rest of the application running.
- **Work without disturbing you**: `click_element`, `type_text` and `select_item` accept `backgroundOnly=true`. Winsight then uses neither the mouse, nor the keyboard, nor the focus. The application may still react on its own, for example by opening a dialog.
- **Read a full window at lower cost**: `observe_scene(format="compact")` gives one short row per element, up to 1000 elements or 40,000 characters in one answer.
- **Keep applications out of reach**: `WINSIGHT_DENIED_PROCESS_NAMES` lists, by process name and not by Start menu name, the applications that Winsight may not read, drive or launch. It wins over the allow lists. It guards against mistakes: an agent that can run commands can go around it.
- **A stop switch**: "Stop Winsight" and "Resume Winsight" in the Start menu, or `winsight-mcp.exe`, with its full path, and `--stop` or `--resume`. Actions on the screen are refused at once, typing stops between two characters, a drag in progress is cancelled, and reading keeps working. The stop lasts, even after a restart, until you resume.
- **"Verified" only when it was observed**: `act_verified` could report success when the application had crashed, when a window had only been renamed, or after an incomplete search. These cases now answer what really happened, for example `process_exited` with the exit code.

The full list is in the [changelog](https://github.com/VBlackJack/winsight/blob/v0.9.0/CHANGELOG.md).

## Upgrade notes

- **The application that hosts Winsight is now protected.** Actions on the IDE, terminal or chat client that started the server are refused with `own_host_protected`. If an unattended run drives its own IDE or terminal, set `WINSIGHT_ALLOW_OWN_HOST=1`, otherwise it stops there.
- **Your client may ask for confirmation more often**: `launch_app` and `compare_visual_baseline` are now announced as destructive, because they can start a program or overwrite a file.
- `compare_visual_baseline` refuses unknown arguments instead of ignoring them.
- `close_app` no longer closes `ApplicationFrameHost` or `explorer` as a whole, because they show the windows of other applications. It closes one of their windows, or answers `shared_host_process`.
- A control that has the same name in two child windows of one application is now ambiguous, because both are seen. Use a more precise locator, such as its `automationId`, or its `index` in the list of candidates.
- `run_steps` now returns the pictures of its last four `screenshot` steps, so answers are larger. `includeImages=false` turns this off.
- An expectation (`window_closed`, `absent`, `any_change`) naming a window that was not observed is refused before anything is sent. A saved profile can stop there.
- With a list of allowed or denied processes set, a screen capture with `allowOccluded=true` is refused, and the WebView2 tools also check the application that contains the page.
- Close the client applications before updating, then reopen them, as the [installation guide](https://github.com/VBlackJack/winsight/blob/v0.9.0/docs/installation.html) says. When updating from v0.7.0 or earlier, read the [v0.8.0 notes](https://github.com/VBlackJack/winsight/blob/v0.9.0/docs/release-notes-v0.8.0.md) first.

## Known limits

- Programs running as administrator, the lock screen and the Windows permission prompts stay out of reach.
- In the picture of the desktop, a window that Windows enlarges for a monitor with another scale is drawn as a plain grey area. Capture that window with `capture_screenshot` and `captureSource="screen"` instead.
- While `WINSIGHT_DENIED_PROCESS_NAMES` is set, a minimized Microsoft Store application must be restored before it can be closed, even when it is permitted.
- `observe_desktop` is not part of the compact tool profile (`WINSIGHT_TOOL_PROFILE=compact`).
- Stopping covers the actions of Winsight only: a program that was already started keeps running.
- The limits listed in the [v0.8.3 notes](https://github.com/VBlackJack/winsight/blob/v0.9.0/docs/release-notes-v0.8.3.md#known-limits) still apply.

## Install

**Recommended for desktop users:** download and run `Winsight-Setup-0.9.0-win-x64.exe`. The English/French wizard installs for the current Windows user without administrator rights and configures supported MCP clients.

For the portable archive, download `winsight-0.9.0-win-x64.zip` and `SHA256SUMS.txt`, verify the SHA-256 hash with `Get-FileHash -Algorithm SHA256`, extract all files into a dedicated directory, and point your MCP client to `winsight-mcp.exe`.

## Validation

- Release build: 0 warnings, 0 errors (`net10.0-windows10.0.19041.0`).
- Unit tests: 2,021 passed, 0 failed (`1,134` Core, `887` MCP; 2 ONNX real-model integration tests skipped when local model fixtures are absent).
- End-to-end tests on real windows: 160 passed, 1 skipped (it needs a local vision model), run by CI with the smoke check and the NuGet audit.
- MCP smoke check: 72 tools derived from the sources and discovered.
- Not tested: monitors with different scales, and the two new Start menu entries installed by the wizard. The commands behind them were tested. The installer was not tested again in a virtual machine.

---

[Notes de version en francais](https://github.com/VBlackJack/winsight/blob/v0.9.0/docs/fr/release-notes/v0.9.0.md)
