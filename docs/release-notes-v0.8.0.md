# Winsight v0.8.0 - 2026-12-22

Robustness release. Applications started by Winsight no longer touch its protocol channel, WebView2 tools answer much faster, emoji reach a web page intact, and a batch that was cancelled or whose answer was lost can say which steps ran. No tool argument was added or removed. When updating from v0.6.0 or earlier, read the [v0.7.0 upgrade notes](https://github.com/VBlackJack/winsight/blob/v0.8.0/docs/release-notes-v0.7.0.md#upgrade-notes) first: that version has breaking changes.

## Highlights

- **Launched applications stay out of the protocol channel**: an application started by `launch_app` used to receive the pipes of the server. A console program could write into the MCP channel, and the application kept it open after the server had gone, so the client did not see the server stop. Launched applications no longer receive these pipes.
- **WebView2 detection without the wait**: `detect_webview2_endpoints` and the CDP tools read the process table directly instead of querying WMI, which had no time limit. On a machine with about a thousand processes, a detection took 1.8 to 2.9 seconds and now takes 0.07 to 0.5. `observe_scene`, which runs the same detection on windows that expose few elements, gains the same time.
- **The journal of the last batch**: `memory.lastBatch` in `get_agent_state` tells how the last `run_steps`, `replay_steps`, `run_verified_steps` or `run_app_profile` ended, or that it is still running, which steps ran, and which one was interrupted. It is kept when the client cancelled the call or stopped waiting, so read it before running a batch again: the input of the interrupted step may already have been sent. For each step it keeps the action, your label and a failure code, never a message, a value or typed text. `get_session_memory` and `winsight://state` show it too.
- **Emoji in web pages**: `type_into_webview` turned emoji and other characters outside the basic multilingual plane into replacement characters. They now arrive whole, in a text field as in an xterm.js terminal.
- **Cancelling stops the typing**: `type_into_webview` stops when the client cancels, and releases the key it was pressing. If the page no longer answers, it gives up within about a second.
- **An installer that says what it does**: the welcome page, which warns that an update closes running Winsight servers, was never displayed. It is now, and the message about a locked file says what to do.
- **Half a character is refused by name**: an argument holding half of an emoji made every tool answer with a bare protocol error. The call is now refused with `invalid_arguments` and a sentence that says why.

The full list is in the [changelog](https://github.com/VBlackJack/winsight/blob/v0.8.0/CHANGELOG.md).

## Upgrade notes

Behaviour to be aware of:

- **Console programs**: a console program started by `launch_app`, `cmd.exe` and `powershell.exe` included, has no console window of its own when the server talks to its client over pipes, which is the usual case. What it prints is not shown anywhere. If it is still running at the end of the wait, `launch_app` answers `window_timeout` and leaves it running. To see it, launch a terminal application that has its own window.
- **WebView2 detection**: when the process table cannot be read, the call fails instead of reporting that there is no endpoint.
- **`type_into_webview`**: a character outside the basic multilingual plane (most emoji) is inserted without a key press, so a page that reacts only to `keydown` does not see it, and it counts for 1 in `dispatchedEvents` where an ordinary character counts for 2. A text made only of spaces, newlines or tabs is accepted.
- **Cancelled verified batches**: `run_verified_steps` and `run_app_profile` end as cancelled when the cancellation comes during a step, unless that step was the last one and verified. They used to report `stopped`, and `run_verified_steps` observed the window again first.
- **Traces**: with tracing on, a call that ended as cancelled leaves a line with `cancelled: true`. A cancelled `run_steps` or `replay_steps` now writes its replay file whenever a completed one would.

For code that uses the `Winsight.Core` library directly:

- `CdpKeyEventFactory.CreateSequence` can return an event of type `CdpKeyEventFactory.InsertText`, to be sent with `Input.insertText`, and throws `ArgumentException` on half of a surrogate pair.
- When cancelled, `StepRunner.Run` throws `BatchCanceledException`, an `OperationCanceledException` that carries the steps already run. A second overload tells an `IStepObserver` about each step.
- `BatchResult` has a new optional last member, `Cancelled`: recompile code that builds or deconstructs it.
- `WebView2Detector.Detect` throws `Win32Exception` when the process table cannot be read.

After updating, restart **every** MCP client application: a server that is already running keeps the old version.

## Known limits

- Typing emoji was checked in a headless Edge, in a text field and in xterm.js, not in an installed application that embeds WebView2.
- Detection was not checked against a WebView2 application running as administrator.
- Only the batch started last is kept, with its last 50 steps, until `clear_session_memory` or the end of the server. Dry runs and batches refused before their first step are not recorded: check `startedAtUtc`.
- If an application starts its Winsight server again while setup is replacing files, setup stops on a locked file and says so. Close the application and choose Try again: the update then completes.
- Uninstalling while servers are running cleans the client configurations but leaves the files in use behind, and the servers keep running. Close the client applications first.
- The limits listed in the [v0.7.0 notes](https://github.com/VBlackJack/winsight/blob/v0.8.0/docs/release-notes-v0.7.0.md#known-limits) still apply.

## Install

**Recommended for desktop users:** download and run `Winsight-Setup-0.8.0-win-x64.exe`. The English/French wizard installs for the current Windows user without administrator rights and configures supported MCP clients.

For the portable archive, download `winsight-0.8.0-win-x64.zip` and `SHA256SUMS.txt`, verify the SHA-256 hash with `Get-FileHash -Algorithm SHA256`, extract all files into a dedicated directory, and point your MCP client to `winsight-mcp.exe`.

## Validation

- Release build: 0 warnings, 0 errors (`net10.0-windows10.0.19041.0`).
- Unit tests: 1,315 passed, 0 failed (`878` Core, `437` MCP; 2 ONNX real-model integration tests skipped when local model fixtures are absent).
- End-to-end tests on a Windows CI runner: 92 passed on live windows, 1 skipped (the vision-grounding test, without a model).
- MCP smoke check: 71 tools derived from the sources and discovered.
- NuGet audit: no known vulnerable package.
- Installer, in a Windows 11 virtual machine: update from v0.4.0 through the wizard with 28 servers running, and again with 6 clients that restart their server at once. Installed files, client configurations and the installed server were checked.

---

[Notes de version en francais](fr/release-notes/v0.8.0.md)
