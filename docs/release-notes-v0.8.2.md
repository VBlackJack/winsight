# Winsight v0.8.2 - 2026-12-22

Corrective release for shared desktops: background actions now run while you are using the PC, and they leave your keyboard focus alone.

## Highlights

- **Background actions run while a person is active**: `backgroundOnly=true` on `act_verified` and `run_verified_steps` was refused with `user_active` as soon as `WINSIGHT_YIELD_TO_USER_MS` was set, which is what the installer option "Let me keep the mouse and keyboard" does. These actions send no mouse or keyboard input, so they now run. Every other screen-changing action still waits for you, and a locked session still refuses everything.
- **The keyboard focus stays where you type**: Windows gives the focus to a control before most automated actions. A background action now turns this off, so what you type is not redirected. It also never falls back to a real click.
- **`select_item` closes the list it opened**: when the requested item did not exist, the drop-down list stayed open on the screen.

The full list is in the [changelog](https://github.com/VBlackJack/winsight/blob/v0.8.2/CHANGELOG.md).

## Upgrade notes

- With the mouse and keyboard option enabled, an agent can now act in the background while you work. To refuse every action while you are active, as v0.8.1 did in practice, there is no setting yet: ask the agent not to use `backgroundOnly`.
- Close the client applications before updating, then reopen them, as the [installation guide](https://github.com/VBlackJack/winsight/blob/v0.8.2/docs/installation.html) says. When updating from v0.7.0 or earlier, read the [v0.8.0 notes](https://github.com/VBlackJack/winsight/blob/v0.8.2/docs/release-notes-v0.8.0.md) first.

## Known limits

- An application can still react on its own to a background action, for example by opening a dialog. Avoid background actions in the application the person is working in.
- `backgroundOnly=true` refuses an editable drop-down list that can only be closed with a click. The standard Windows lists are not concerned.
- The limits listed in the [v0.8.0 notes](https://github.com/VBlackJack/winsight/blob/v0.8.2/docs/release-notes-v0.8.0.md#known-limits) still apply.

## Install

**Recommended for desktop users:** download and run `Winsight-Setup-0.8.2-win-x64.exe`. The English/French wizard installs for the current Windows user without administrator rights and configures supported MCP clients.

For the portable archive, download `winsight-0.8.2-win-x64.zip` and `SHA256SUMS.txt`, verify the SHA-256 hash with `Get-FileHash -Algorithm SHA256`, extract all files into a dedicated directory, and point your MCP client to `winsight-mcp.exe`.

## Validation

- Release build: 0 warnings, 0 errors (`net10.0-windows10.0.19041.0`).
- Unit tests: 1,326 passed, 0 failed (`887` Core, `439` MCP; 2 ONNX real-model integration tests skipped when local model fixtures are absent).
- Focus measured on a WinForms window in another process: kept for 22 of 22 background actions, moved by 10 of 10 ordinary ones.
- End-to-end tests, smoke check and NuGet audit: run by CI on the published commit. New scenarios check on real windows that a background action runs while a person is active and leaves the foreground window and the pointer alone.
- The installer itself is unchanged since v0.8.0 and was not tested again in a virtual machine.

---

[Notes de version en francais](fr/release-notes/v0.8.2.md)
