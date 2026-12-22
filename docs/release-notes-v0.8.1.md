# Winsight v0.8.1 - 2026-12-22

Documentation release. The program does the same as v0.8.0: no tool, argument or behaviour changed. If v0.8.0 is already installed, updating only brings the corrected guides. When updating from v0.7.0 or earlier, read the [v0.8.0 notes](https://github.com/VBlackJack/winsight/blob/v0.8.1/docs/release-notes-v0.8.0.md) first.

## Highlights

- **The recommended loop is the one the server teaches**: the README and the runbook still described the `observe` and `plan_steps` loop. They now describe `observe_scene` then `act_verified`, as `get_winsight_guide` does, and say to read `memory.lastBatch` after a cancelled or lost batch.
- **Every tool is in the README**: ten tools were missing from its table, among them `run_verified_steps`, `wait_any` and `select_file_dialog`. A test now checks that the README and the tools reference name every tool.
- **Updating and uninstalling**: the installation guide and the runbook say to close the client applications first, what to do when setup reports a file that could not be replaced, and what stays on disk when Winsight is uninstalled while servers are running.
- **The verified control guide matches the code**: when an action is reported as `stale`, what cuts an observation, which actions a batch or a profile refuses, what a cancelled batch returns, and how `wait_any` compares text.
- **Smaller corrections**: the error shape at the tool boundary, the optional input hook, captures of hidden windows, the confidence of the local vision model (always 1.0), and the Inno Setup version in the French runbook.

The full list is in the [changelog](https://github.com/VBlackJack/winsight/blob/v0.8.1/CHANGELOG.md).

## Known limits

- `backgroundOnly=true` does not lift the refusal set by `WINSIGHT_YIELD_TO_USER_MS`, although the description of `run_verified_steps` says so: while a person is active, a native action answers `blocked` with `user_active` in its message. The guide now says what the program does.
- The limits listed in the [v0.8.0 notes](https://github.com/VBlackJack/winsight/blob/v0.8.1/docs/release-notes-v0.8.0.md#known-limits) still apply.

## Install

**Recommended for desktop users:** download and run `Winsight-Setup-0.8.1-win-x64.exe`. The English/French wizard installs for the current Windows user without administrator rights and configures supported MCP clients.

For the portable archive, download `winsight-0.8.1-win-x64.zip` and `SHA256SUMS.txt`, verify the SHA-256 hash with `Get-FileHash -Algorithm SHA256`, extract all files into a dedicated directory, and point your MCP client to `winsight-mcp.exe`.

## Validation

- Release build: 0 warnings, 0 errors (`net10.0-windows10.0.19041.0`).
- Unit tests: 1,316 passed, 0 failed (`878` Core, `438` MCP; 2 ONNX real-model integration tests skipped when local model fixtures are absent).
- End-to-end tests, smoke check and NuGet audit: run by CI on the published commit.
- The installer itself is unchanged since v0.8.0 and was not tested again in a virtual machine.

---

[Notes de version en francais](fr/release-notes/v0.8.1.md)
