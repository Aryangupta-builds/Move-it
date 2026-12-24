# Phase 10: File Explorer integration (Store edition)

Status: implemented in source. Not compiled or run here (no Windows machine in the authoring environment). CI builds the DLL and the Store package; the checks listed under "What to read" are in `tools/test_shell_menu.py` and `MoveIt.exe --selftest`.

## What the repository already had

| Piece | Direct build | Store edition before Phase 10 |
|---|---|---|
| Right-click "Share with MOVE IT" > Locally / Globally | `installer.iss` registry entries | `shellext/MoveItMenu.cpp` + manifest `windows.fileExplorerContextMenus` |
| "Send to > Move It" | `{usersendto}` shortcut from the installer | none |
| Folder organizing from Explorer | none (only inside the app) | none |

## Audit: what the Store allows

| Wish | Store-compatible way | Result |
|---|---|---|
| Right-click items for files and folders | Manifest `windows.fileExplorerContextMenus` + a COM `IExplorerCommand` DLL in the package. Shows in the Windows 11 menu. No registry write. | Kept; now four commands |
| "Send to > Move It" | A packaged app cannot add a real Send to shortcut: files created under AppData are redirected to a private per-package location, so Explorer never sees them (Microsoft: "Understanding how packaged desktop apps run on Windows"). Replacement: manifest `windows.shareTarget` (Windows Share button / share sheet), plus the menu entry "Send to a device". | Partly restored. The item is not in the Send to submenu. The person is told so (`StoreEdition.Explain(ExplorerSend)`) |
| Quick Share | Already the menu's Locally / Globally | Unchanged |
| Folder organizing action | New menu command, folders only | Restored |
| Registry shell verbs | Not allowed to write from the package, and not needed | Not used |
| Own shell extension DLL beyond the package's COM server | Not needed | Not added |

Sources checked (Microsoft Learn): "Receive content in your app: integrate Windows Share" (packaged desktop apps declare `windows.shareTarget` and check `ExtendedActivationKind.ShareTarget`; reserve `SupportsAnyFileType` for general-purpose file movers) and "Understanding how packaged desktop apps run on Windows" (writes under AppData are redirected).

## What was added

- `shellext/MoveItMenu.cpp`: the cascade is now Locally (same Wi-Fi), Globally (anywhere), Send to a device (laptop or phone), Organize this folder.
  - "Organize this folder" is hidden unless exactly one item is chosen and it is a real folder (a `.zip` is a folder to Explorer, so it is excluded with `SFGAO_STREAM`).
  - The DLL still only starts `MoveIt.exe` with paths. It reads, sends, writes and deletes nothing. Command lines: `--share --local|--global <paths>`, plain `<paths>` (Send to a device, the same as the old Send to), `--organize <folder>`.
- `store/Package.appxmanifest.template`: `windows.shareTarget`, `SupportsAnyFileType`, data format `StorageItems` only (no text, no images).
- `src/App/ShareTargetIntake.cs`: reads the shared items on start (Store build only; the direct build is not packaged and returns nothing), keeps only files and folders that exist on this PC, always calls `ReportCompleted`. Cloud-only or virtual items are counted and the person is told. Paths then take the same road as "Send to > Move It": the question "Which device receives them?".
- `src/App/ShellShare.cs`, `src/App/App.xaml.cs`: the `--organize` switch, handed to an already running Move It over the same user-only pipe; one existing folder only. `QueueOrganize` opens the Folder Organizer.
- `src/Cleanup/FolderToolsUi.cs`: takes the folder once and chooses it. It does not preview, sort or delete anything. The person still presses Preview and "Sort now". Note: choosing a folder in the Organizer has always given it the default Move It icon (existing behavior, unchanged).
- `installer/installer.iss` (direct build): "Organize this folder with MOVE IT" under `Directory\shell`, one key, removed on uninstall. The existing Share and Send to entries are untouched.
- `src/App/StoreEdition.cs`: `ExplorerShare` (Full / Full), `ExplorerSend` (Full / Partial), `ExplorerOrganize` (Full / Full). `src/App/ExplorerIntegration.cs` lists which route each action takes in each edition; `--selftest` checks that the Store edition never uses an installer route and the direct build never relies on the manifest.

## Security notes

- No elevation, no registry write and no new capability in the Store package.
- Nothing is sent, moved or deleted by Explorer: every route ends in a question or a preview inside Move It.
- Paths are checked again inside Move It (fully qualified, not `\\.\`, must exist). The pipe is `CurrentUserOnly`.
- `SupportsAnyFileType` is declared because Move It is a general-purpose file mover. If certification objects, remove the `windows.shareTarget` block from the template: the menu entry "Send to a device" keeps working without it.

## What is not done, and why

- A real "Send to" submenu item in the Store edition: not possible for a packaged app (see audit).
- Not checked on a real Windows 11 machine: how Explorer orders the four commands, and whether the Share button appears for folders in every Windows build. Both depend on Windows, not on Move It code.

## What to read if you want to check the code

`tools/test_shell_menu.py` (manifest, DLL, switches, no registry or Send to shortcut in the Store code) and `SelfTestStore.cs` (gate table, `ExplorerIntegration.Check`).
