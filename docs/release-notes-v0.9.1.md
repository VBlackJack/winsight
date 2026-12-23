# Winsight v0.9.1 - 2026-12-23

Corrective release for applications that freeze: Winsight no longer waits for them without end, and no longer reports as a fact what it could not read. It also keeps everything already saved while you have stopped it.

## Highlights

- **A frozen application no longer blocks Winsight**: taking a picture of a frozen window, reading its text or comparing it with a reference never came back. These calls now wait 5 seconds at most, then answer `target_not_responding`.
- **"I could not read it" is no longer "it is not there"**: a frozen window used to be described as empty, and a search in it could answer "not found". Searches now fail with `target_not_responding`, and the tools that describe a window say that their answer is partial (`truncated`).
- **A busy application is not a failure**: the waits (`wait_for_visual_change`, `wait_for_visual_stable`, `wait_any`) keep trying until their own time limit, and say at the end that the window did not answer. In `wait_any`, the other conditions are still tried.
- **Stopping also protects what is saved**: while you have stopped Winsight, no reference image or application profile is created or replaced, no existing capture is overwritten, and old captures are not cleaned up. Before, a tool could still do all of this.
- **Nothing is sent after a cancellation**: in `run_steps`, an action could still leave after the batch was cancelled, or after its time was over, when the picture before that action had been slow to come.

The full list is in the [changelog](https://github.com/VBlackJack/winsight/blob/v0.9.1/CHANGELOG.md).

## Upgrade notes

- A search in a window that does not answer, or `inspect_ui_tree` on it, used to say "No top-level window found", or "No window of process ... has a title containing ..." when `windowTitle` was given. It now fails with `target_not_responding`. Adapt the scripts that look for the old texts.
- While one window of an application does not answer, a locator with an `index` is refused, because the index could point to another element. Give `windowTitle` to search a window that answers.
- `diff_ui`, `act_and_observe` and `click_and_wait` list fewer changes when one side was read only in part, because the window did not answer or is too large (more than 200 actionable elements): an element that is merely missing from that side is no longer listed as added or removed. The verdict can then be `inconclusive` where it was `changed`.
- `observe` and `act_and_observe` can succeed without the picture you asked for: `screenshotError` then says why.
- In `run_steps`, the action before a `wait_visual_change` is not sent when the window does not answer in time for the picture before it.
- Close the client applications before updating, then reopen them, as the [installation guide](https://github.com/VBlackJack/winsight/blob/v0.9.1/docs/installation.html) says. When updating from v0.8.3 or earlier, read the [v0.9.0 notes](https://github.com/VBlackJack/winsight/blob/v0.9.1/docs/release-notes-v0.9.0.md) first.

## Known limits

- An application that was already frozen is reported in a few seconds. One that freezes while it is being read costs up to about 35 seconds, once: this limit belongs to Windows UI Automation and also protects the actions, so Winsight does not shorten it.
- `select_file_dialog`, `get_focused_element` and the reading of tooltips do not have this protection yet, nor does `select_item` in drop-down lists, tabs and lists, except a WPF list that loads its items on demand, searched by exact name (`itemName`).
- The limits listed in the [v0.9.0 notes](https://github.com/VBlackJack/winsight/blob/v0.9.1/docs/release-notes-v0.9.0.md#known-limits) still apply.

## Install

**Recommended for desktop users:** download and run `Winsight-Setup-0.9.1-win-x64.exe`. The English/French wizard installs for the current Windows user without administrator rights and configures supported MCP clients.

For the portable archive, download `winsight-0.9.1-win-x64.zip` and `SHA256SUMS.txt`, verify the SHA-256 hash with `Get-FileHash -Algorithm SHA256`, extract all files into a dedicated directory, and point your MCP client to `winsight-mcp.exe`.

## Validation

- Release build: 0 warnings, 0 errors (`net10.0-windows10.0.19041.0`).
- Unit tests: 2,171 passed, 0 failed (`1,225` Core, `946` MCP; 2 ONNX real-model integration tests skipped when local model fixtures are absent).
- MCP smoke check: 72 tools derived from the sources and discovered.
- The same calls replayed on frozen applications before and after the change: every one now answers.
- End-to-end tests on real windows and NuGet audit: run by CI on the published commit.
- The installer itself is unchanged since v0.9.0 and was not tested again in a virtual machine.

---

[Notes de version en francais](https://github.com/VBlackJack/winsight/blob/v0.9.1/docs/fr/release-notes/v0.9.1.md)
