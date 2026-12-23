# Winsight v0.8.3 - 2026-12-23

Corrective release for long lists: `select_item` now reaches the items a WPF application has not displayed yet.

## Highlights

- **Long lists work without scrolling first**: a long WPF list creates its items only when it displays them. Asking for one further down failed with an unexpected error in a list, or with "not found" in a drop-down list, a tree or a grid. `select_item` now makes the application show the item, checks what the item displays, then selects it. With `backgroundOnly=true` on `act_verified` or `run_verified_steps`, it also works in the background, without taking your keyboard focus.
- **Items can be named by the text on the screen**: in some lists, an item that is not displayed yet is known only by a technical name. An exact `itemName` now also finds it by the text it shows once displayed. This search stops after 5 seconds, and the error then says how many items were checked.
- **No silent wrong choice in a drop-down list**: `itemNameContains` and `itemNamePattern` compared only the displayed items of a WPF drop-down list that creates its items on demand. They now compare all of them, and refuse a request that several items match, or a list too long to compare entirely.
- **Clearer failures**: when nothing is selected, a list, a tree or a grid goes back to where it was. Errors list at most 50 names, and a failed search in a WPF tree says that closed branches were not searched.

The full list is in the [changelog](https://github.com/VBlackJack/winsight/blob/v0.8.3/CHANGELOG.md).

## Upgrade notes

- A partial name that used to select an item in a long WPF drop-down list can now be refused, because other items match too or because the list is too long to compare entirely (5 seconds or 10,000 items). Use the exact `itemName`, or a more precise text.
- Close the client applications before updating, then reopen them, as the [installation guide](https://github.com/VBlackJack/winsight/blob/v0.8.3/docs/installation.html) says. When updating from v0.7.0 or earlier, read the [v0.8.0 notes](https://github.com/VBlackJack/winsight/blob/v0.8.3/docs/release-notes-v0.8.0.md) first.

## Known limits

- In a tree, a branch that is closed or not displayed yet is not searched: expand it or scroll to it first.
- A grid row or a tree node is found by its accessible name, which is often the one of its data object and not the text it shows.
- In a list whose items are known by a technical name, `itemNameContains` and `itemNamePattern` can miss an item that is not displayed yet, or not see that it matches too. Prefer the exact `itemName` there.
- An item that the application keeps hidden can still count as a match while it is not displayed: a partial name is then refused as ambiguous, and in a tree or a grid it can mask a later item of the same name. Use the exact `itemName`, or scroll to the item first.
- The limits listed in the [v0.8.2 notes](https://github.com/VBlackJack/winsight/blob/v0.8.3/docs/release-notes-v0.8.2.md#known-limits) still apply.

## Install

**Recommended for desktop users:** download and run `Winsight-Setup-0.8.3-win-x64.exe`. The English/French wizard installs for the current Windows user without administrator rights and configures supported MCP clients.

For the portable archive, download `winsight-0.8.3-win-x64.zip` and `SHA256SUMS.txt`, verify the SHA-256 hash with `Get-FileHash -Algorithm SHA256`, extract all files into a dedicated directory, and point your MCP client to `winsight-mcp.exe`.

## Validation

- Release build: 0 warnings, 0 errors (`net10.0-windows10.0.19041.0`).
- Unit tests: 1,335 passed, 0 failed (`896` Core, `439` MCP; 2 ONNX real-model integration tests skipped when local model fixtures are absent).
- New scenarios on real windows: 38, covering lists, drop-down lists, trees and a grid of about 60 items, and a list of 5,000 items.
- The same requests replayed on ten WPF and WinForms controls against v0.8.2: every request that worked still works. None of them was one of the ambiguous partial names described in the upgrade notes.
- End-to-end tests, smoke check and NuGet audit: run by CI on the published commit.
- The installer itself is unchanged since v0.8.0 and was not tested again in a virtual machine.

---

[Notes de version en francais](fr/release-notes/v0.8.3.md)
