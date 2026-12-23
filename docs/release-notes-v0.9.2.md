# Winsight v0.9.2 - 2026-12-24

Corrective release for the installer: updating while Winsight is running now works as announced. The program itself is the same as v0.9.1.

## Highlights

- **The installer closes the running Winsight servers by itself**: it used to ask Windows to do it. When Windows counted the system itself among the users of a Winsight file, nothing was closed and the update stopped on a locked file. This happened on a real computer with 23 servers running.
- **No server can start in the middle of an update**: an application that started Winsight again at the wrong moment made the update fail. This is no longer possible until every file is in place.
- **All or nothing**: when a server cannot be closed, for example because it was started as administrator, setup says so before it replaces any file. The installed version stays as it was. The servers that could be closed are closed all the same: restart the applications that use them. Before, setup could stop halfway and leave a folder that mixed two versions.
- **Other programs are left alone**: setup used to force the closing of any program that had a Winsight file open. It now asks you to close it (for unattended updates, see exit code 5 below).

The full list is in the [changelog](https://github.com/VBlackJack/winsight/blob/v0.9.2/CHANGELOG.md).

## Upgrade notes

- The fix is in the new installer, so it already applies when you update to v0.9.2 from an earlier version.
- Restart the applications that use Winsight after the update: their connection to the old server is closed. Closing them before the update, as the [installation guide](https://github.com/VBlackJack/winsight/blob/v0.9.2/docs/installation.html) says, is still the simplest way.
- For unattended updates, the exit codes to know are:
  - 7: a server could not be closed, or another program holds the server file. No file was changed. `/NOCLOSEAPPLICATIONS` closes no server, so it gives this code while one is running.
  - 5: the copy stopped on another file in use. Some files are already replaced and `winsight-mcp.exe` is missing. Close the program that uses the file, then run setup again.
  - 3: the files are installed but a client could not be configured, as before.
- The Cancel button is disabled while files are being copied. If the copy stops all the same, because the computer stops or because you cancel from the message about a file in use, `winsight-mcp.exe` is missing: run setup again.
- When updating from v0.9.0 or earlier, read the [v0.9.1 notes](https://github.com/VBlackJack/winsight/blob/v0.9.2/docs/release-notes-v0.9.1.md) first.

## Known limits

- Uninstalling while servers are running still leaves some files on the disk: close the applications that use Winsight first.
- The limits listed in the [v0.9.1 notes](https://github.com/VBlackJack/winsight/blob/v0.9.2/docs/release-notes-v0.9.1.md#known-limits) still apply.

## Install

**Recommended for desktop users:** download and run `Winsight-Setup-0.9.2-win-x64.exe`. The English/French wizard installs for the current Windows user without administrator rights and configures supported MCP clients.

For the portable archive, download `winsight-0.9.2-win-x64.zip` and `SHA256SUMS.txt`, verify the SHA-256 hash with `Get-FileHash -Algorithm SHA256`, extract all files into a dedicated directory, and point your MCP client to `winsight-mcp.exe`.

## Validation

- Release build: 0 warnings, 0 errors (`net10.0-windows10.0.19041.0`).
- Unit tests: 2,171 passed, 0 failed (`1,225` Core, `946` MCP; 2 ONNX real-model integration tests skipped when local model fixtures are absent).
- MCP smoke check: 72 tools derived from the sources and discovered.
- New update test, run by CI on every change: a test copy of Winsight is updated while its servers are running, and while one is started again without pause. The test also checks that setup refuses the update and changes no file when `/NOCLOSEAPPLICATIONS` is given with servers running, and when another program holds the server file. The pages of the wizard were also checked in French, for a refused and for a successful update.
- Not tested: a server started as administrator, and another user's session.
- End-to-end tests on real windows and NuGet audit: run by CI on the published commit.

---

[Notes de version en francais](https://github.com/VBlackJack/winsight/blob/v0.9.2/docs/fr/release-notes/v0.9.2.md)
