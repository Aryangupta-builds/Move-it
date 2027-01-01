# Upgrade Phase 3: Explorer "Sync Selected Folders" and Folder Sync groups

Status: **written, not compiled, not run.** No .NET SDK or Windows is available where this was written. The checks that exist are listed at the end.

## What was added

| Piece | Files |
|---|---|
| Store edition: its own top-level command "Sync Selected Folders with MOVE IT" (own COM class + manifest verb, folders only; whole selection in ONE start; shown only for two or more folders, never for a `.zip`) | `shellext/MoveItMenu.cpp`, `store/Package.appxmanifest.template` |
| Direct build verb `Directory\shell\MoveIt.SyncFolders`. With `MoveItMenu.dll` installed (CI builds it for the installer too) it is a COM handler (`ExplorerCommandHandler`) that hides the entry unless two or more folders are selected; without the DLL it falls back to a plain `--sync "%1"` verb (Player model). Uninstall removes both. | `installer/installer.iss`, `.github/workflows/build.yml` |
| Launch switches `--sync`, `--synccount N`, `--synctoolong`, pipe hand-off to a running Move It, early hand-off | `src/App/ShellShare.cs`, `src/App/App.xaml.cs` |
| Store feature gate + Explorer route table | `src/App/StoreEdition.cs`, `src/App/ExplorerIntegration.cs` |
| Group model, persistence (atomic), activity log, include / exclude filter | `src/Sync/SyncGroupModel.cs` |
| Engine: scan, N-folder planner, applier, conflict and deletion resolution | `src/Sync/SyncGroupEngine.cs` |
| Runner: one run per group, interval and folder-watch monitoring, pause / resume / stop | `src/Sync/SyncGroupRunner.cs` |
| Setup page, first-sync preview, management page, review dialogs | `src/Sync/SyncGroupUi.cs` |
| Entry points: Settings row, Utilities tile, link in the pair dashboard, search alias | `MainWindow.xaml`, `UtilitiesUi.cs`, `SyncDash.cs`, `SettingsCatalog.cs` |
| Engine self-test on real temporary folders (`MoveIt.exe --selftest`) | `src/App/SelfTestSyncGroup.cs` |
| Static tests | `tools/test_folder_sync_groups.py`, `tools/test_shell_menu.py` |

The two-folder pair engine (`FolderSync.cs`) is untouched except that `SameSig` became `internal` so the group engine uses the same time tolerance. Groups reuse `LocalSide` for all writes (temporary file, SHA-256 check, replace; old versions to `.moveit-sync-trash`).

## How paths reach Move It

* **Store edition:** the DLL passes the whole selection in one command line: `MoveIt.exe --sync --synccount N "path1" "path2" ...`. If the paths would not fit in 30,000 characters it starts `--sync --synctoolong` instead of splitting the selection, and the setup page tells the person to use *Add folder*.
* **Direct build:** Explorer starts one `MoveIt.exe --sync "%1"` per selected folder (the same model "Share with MOVE IT" uses). The running Move It waits until they stop arriving (0.7 seconds after the last), then shows ONE setup page. A folder that arrives after the page is open is added to that page instead of being dropped.
* Paths are passed as separate quoted arguments (never joined into one string), parsed as full paths, checked with `Directory.Exists`, de-duplicated, and a trailing backslash such as `D:\` is escaped. Unicode and long paths are carried through; the sync code itself is .NET file I/O, which handles long paths. Files in the selection, or items without a file system path, are reported as "left out" when `--synccount` says more were selected than arrived.
* Arriving never starts a sync. The setup page opens and waits.

## Setup page

Lists name and full path of each folder with a count; each can be removed, more can be added. The person must choose **Two-way** or **One-way** (no default); one-way requires choosing the source. Options: subfolders, include and exclude patterns, conflict handling, deletion handling, when to sync. A plain-language summary updates as choices change. **Create and compare** asks for confirmation with that summary. Folders are refused when a drive root, the whole user profile, Windows / Program Files / AppData, a duplicate, or one folder inside another.

## Safety rules in the engine

* **First sync = baseline.** It copies files missing from some folders, treats differing files as conflicts, and plans no deletions at all. The baseline (last version every folder agreed on) is stored per group in `%LOCALAPPDATA%\MoveIt\sync\groups`.
* **Unreachable is not empty.** A missing folder stops the run. A subfolder that cannot be listed makes its files "unknown": they are skipped, never judged deleted. Links and junctions are not followed.
* **Deletions** are only ever planned after a baseline exists, are moved to `.moveit-sync-trash` (never erased), need approval unless the group's policy is "automatic", and even then a batch larger than max(10, a quarter of the baseline) or a folder that suddenly looks empty needs a person. Each file is checked again just before it moves.
* **Conflicts** (same file changed in two folders, or deleted in one and changed in another) are never guessed. Policies: ask, keep both (older version saved beside the file), newest wins (older version saved in the trash first). A policy never deletes an edited file. In a one-way group the source is never overwritten.
* **No loops.** Copies keep the source's modified time and are written to the baseline, so a following check finds nothing to do. The watcher ignores `.moveit-tmp` and the trash folder.
* **Interruption.** A copy is a temporary file that is verified, then replaced; leftovers older than an hour are removed. State is saved every 50 files and at the end; the next plan finds already-copied files equal. There is no mid-file resume: an interrupted file is copied again from the start.
* **Rename detection** only when exactly one file vanished from a folder and exactly one new file with the same size and time appeared in it; otherwise it stays a deletion to review plus a new file.
* Enough free space is checked per destination before copying.

## Monitoring

Manual, every 5 / 15 / 60 minutes, or watch (a folder watcher plus a 30-minute safety check, 5 seconds after changes stop). These run only while Move It is running (it can stay in the tray); there is no Windows service. Automatic runs never perform the first sync, stop when a folder is unavailable, copy new and changed files and follow the saved deletion and conflict policies.

## Management page

Settings > Sync > Sync groups (also Utilities and the pair dashboard): status per group, Sync now / Stop, Pause / Resume, Resolve conflicts, Review deletions, Recent activity and errors, Change options, Stop syncing (files are not touched).

## Changing a group later

*Sync groups > More > Change folders or direction* reopens the setup page filled with the group. Changing only the options keeps everything. Changing the folders, the source or the direction **starts the group over**: the old baseline is discarded (it would read a newly added folder as "everything was deleted"), and the next sync is a first sync again: it previews, copies missing files, treats differing files as conflicts and deletes nothing. It is refused while the group is syncing.

## Interrupted and locked files

* Big files (64 MB and up) that were interrupted keep their `.moveit-tmp`; the next run continues from it, but only after comparing it byte for byte with the start of the current source file. A partial copy that does not match is discarded and the file starts over. The SHA-256 of the whole file is still checked at the end. Partial copies older than 3 days are removed. Smaller files are simply copied again.
* A file another program holds open is retried three times within the run; automatic runs then try again after 2 minutes (up to 5 times in a row), and after 5 minutes (up to 12 times) when a folder is unavailable, besides the normal schedule.
* When automatic sync is chosen and Move It does not start with Windows, it offers to turn that on (Windows can refuse; the reason is then shown and nothing is forced).

## Staying alive for automatic sync

Closing the window while any group is set to run by itself (regularly or by watching) hides Move It in the tray instead of exiting, as it already does for share links; the tray is shown if it was off. *Exit* in the tray menu really exits. Together with the "start with Windows" offer, automatic groups keep running across sign-ins. There is still no Windows service: Move It runs as the signed-in person.

## Limitations (honest)

* Not compiled and not run. The first Windows build may need small fixes; run `MoveIt.exe --selftest` (it includes a Folder Sync group check on real temporary folders).
* The direct build's COM handler registration, the Inno `Check:` entries and the new CI step could not be tried here. If the DLL is missing, the direct build uses the plain verb, which also shows for a single folder; the setup page then asks for another folder.
* Windows can still end Move It (sign-out, shutdown, a person choosing Exit); automatic sync resumes at the next start.
* Groups are for folders on this PC (local disks and network shares). Syncing with another laptop stays with the older two-folder pairs; it needs pairing and trust prompts that groups do not have.
* A file held open exclusively by another program for a long time cannot be read by any program and fails with an error; it is retried on later runs.
* The Store manifest and the new COM class could not be validated by the Store tooling here.

## What was and was not verified

* Python source checks (`tools/test_folder_sync_groups.py`, updated `test_shell_menu.py`, and the existing store, search, JSON and style tests) pass.
* The C# was reviewed by hand for compile errors, but it was not built.
* The C++ shell extension was not built.
