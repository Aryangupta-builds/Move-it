# Complete PC Migration: audit and status

Nothing here was compiled or run on Windows (no .NET SDK in the authoring sandbox). Python source checks pass (156 tests). Build both editions before merging.

## Already in the repo (reused, not duplicated)
Folders/placement (Migration, MigrationPlacement, MigrationRules, OsGuard, Sensitive), apps (AppInventory, AppsRestore, BulkInstall), desktop look (DesktopLook: wallpapers per monitor, shortcuts, Store shortcuts, icon layout, undo), parallel/adaptive/compressed transfer, SHA-256 final check + repair (PostMigration), safe post-migration cleanup.

## Added in this change
| File | What |
|---|---|
| `src/Migration/BluetoothMigration.cs` | Read-only WinRT export of paired Classic + LE devices, bounded import, paired-state check, live watcher, "Pair now" via `ms-settings:bluetooth`. No registry, no keys. |
| `src/Migration/BluetoothRepairUi.cs` | Re-Pair Assistant dialog (Ready / Already paired / Skipped, live ticking) and `OfferAfterReceive` (one dialog at a time). |
| `src/Migration/DesktopPersonalization.cs` | HKCU allow-list: theme, transparency, accent, taskbar alignment (Win11), file extensions, hidden files, mouse speed, wheel lines. Undo file written before any change. |
| `src/Migration/MigrationOrchestrator.cs` | UI-free 3-step state machine, Auto/Manual, presets, fastest-link rule, parallelism hint, Pre-Flight Decision Card numbers. |
| `tools/test_pc_migration_modules.py` | Source checks (no keys/registry in BT code, HKCU only, no new capability, wiring). |
Edited: `DesktopLook.cs` (package carries personalization; Undo/CanUndo include it), `DesktopLookUi.cs`, `MainWindow.xaml/.cs`, `CategorySizes.cs`, `RxMultiUi.cs`.

## Gaps still open (not done)
1. **Wizard**: step 1 (Auto/Manual, presets, card) is `MigrationWizardUi.cs`; the Manual per-step prompts (conflict policy, per-app list, personalization groups) and a card with real free space are still open.
2. ~~Manual personalization groups~~ done (`AskPersonalizationGroups`, preference in `MigrationPrefs.cs`).
3. ~~App categories~~ done (`AppCategorizer.cs`, shown on the Software page). Still open: per-app checklist UI with search/category filter, batch install progress/retry polish, settings catalog expansion.
   Settings catalog: added Brave, Vivaldi, Windows Terminal Preview, PowerToys, Sublime Text. Deliberately NOT added: Firefox (bookmarks live in places.sqlite with history and random profile names), Obsidian (its config lists machine-specific vault paths).
4. Performance work in ParallelChunks/Compression/Adaptive (already-compressed extension skip, tiny-file batching, persisted chunk checkpoints) and the final Migration Report categories. These need profiling on real hardware.
5. Wire `MigrationSession.Fastest` / `SuggestedParallelism` into LaptopDirect/Adaptive.

## Manual test checklist
- Auto/complete send with Bluetooth ticked: receiver gets `BluetoothDevices\bluetooth-devices.json`; assistant opens; pairing a device ticks it off; Skip/Undo skip persists.
- Bluetooth off or no radio: note shown, no crash, nothing exported.
- Desktop look apply: theme/accent/taskbar/Explorer/mouse change; "Undo desktop look" restores every value (and removes ones that did not exist).
- Receive with both packages: desktop dialog, then Bluetooth dialog, never two at once.
- `dotnet build` and `dotnet publish -p:StoreBuild=true`; run `python -m unittest discover -s tools -p "test_*.py"`; WACK on the MSIX.

## Speed and resume (task 14): what the audit found
Already present, so left alone: per-file compression decision with magic-byte detection and a measured gate (`Compression.cs`); streams scaled by measured link tier (`Adaptive.cs`, 1 to 6 streams); chunked transfer for files of 64 MB and up with a saved chunk map that is verified from disk before a resume (`ParallelChunks.cs`); saved pending transfer with SHA-256 compare and up to 5 automatic resumes (`Pending.cs`).
Changed: the skip list now also covers `.pdf`, `.avi`, `.mpg`, `.msix` and other containers that are already compressed inside.
Not changed on purpose: batching tiny files needs a protocol change on both laptops and measurements on real hardware (and an older Move It on the other side must still work). Do this only with a benchmark.

## Migration Report (task 15)
`MigrationReport.cs`. Old laptop: the saved transfer report of a Complete migration now ends with Transferred, Verified (SHA-256 both sides, repaired count), Skipped junk (count and size), Left out for safety, and Needs a manual step (files still missing). New laptop: the desktop look, Windows look and Bluetooth steps record what they applied and what is left; one "Migration report" dialog is shown at the end and saved to `%LocalAppData%\MoveIt\Reports\migration-report-*.txt`.
Open: the "Installed" group is only filled by steps that call `MigrationReport.Record(ReportGroup.Installed, ...)`; the apps restore / bulk install screens do not call it yet.

## Tasks 10 and 17
- Wizard card shows the other laptop's real free space (and what would be left) when a laptop is already selected; otherwise it says the check happens on Send (the Send flow still blocks a selection that does not fit).
- The Migration Report "Installed" group is now fed by the bulk install summary; app-settings restore adds Auto-applied / Needs-a-manual-step lines; the apps flow shows and saves one report at its end. Entries are de-duplicated so a Retry does not list an app twice.

## Final pass (this change)
- Manual conflict policy done: wizard asks (Skip identical / Keep both / Replace with verified backup / Ask me), saved in `MigrationPrefs.Conflicts`. Only a Complete PC migration receive follows it (Auto = skip identical, silently); ordinary file receives keep their old prompt. `ReplaceOlder` was renamed `ReplaceWithBackup` because `MoveStaged` has no "older only" mode and a replace always backs up first.
- Apps list: search box added (id, name, group) for long lists.
- Gap 5 (wire `Fastest` / `SuggestedParallelism`) is closed as "already covered": `NetIntel`/`NetRoutes.TierCap` measure the real link and cap `AdaptiveSession` tiers (1 to 6 streams) live, which is better than a guess from adapter type. `MigrationSession.Fastest` stays as a model helper only.
- Still open on purpose: tiny-file batching (protocol change, needs benchmark); Firefox/Obsidian settings (unsafe, see above). Still NOT compiled: build both editions on Windows first.

## Master prompt 2: MoveItBrain, zero junk, OS matrix, size (this change)
| File | What |
|---|---|
| `src/Migration/MoveItBrain.cs` | `DeviceCapabilities` (Bluetooth none/off/on, battery, monitors, DPI, CPU arch, OS build, free space per drive), `OsMigrationProfile` (10to11, 11to11, 10to10, 11to10: what is carried, Win10 shell blobs never carried to 11, winget check first on Windows 10 older than 22H2), `MoveItBrain.Plan` (pure: every decision has a plain reason; Bluetooth gate for both laptops, drive remap to `C:\Users\<user>\Migrated\<drive>`, power, architecture, free space) and the "Junk blocked" badge text. |
| `src/Migration/MigrationRules.cs` | Zero-junk: caches (only inside AppData), `.log`, `.bak`, 0-byte files (not `.gitkeep`/`__init__.py`), old installers in Downloads named setup/install, identical "Copy of" / "name (1)" files (only with a byte-identical original up to 64 MB), Windows Update leftovers, build output and venvs only when the project file next to them proves it. |
| `src/Migration/Migration.cs` | passes the file length to the junk rule. |
| `src/Migration/MigrationWizardUi.cs` | Bluetooth step hidden when this laptop has no adapter. |
| `src/Network/OnDemandBinaries.cs`, `src/LinkShare/OnDemandUi.cs`, `QuickTunnel.cs`, `GlobalLinkSupport.cs`, `ShareLinkUi.cs` | direct build downloads the pinned cloudflared once. |
| `MoveIt.csproj` | size settings (see `docs/store/PERFORMANCE.md`). |

Already there and reused: `SHGetKnownFolderPath`-based folder resolution (`PlaceEnv.KnownFolder`, handles OneDrive redirection), multi-drive placement (`SameDrives` / `NewDrive` / `Folder`), `TierCap` link speed, per-OS handling of `TaskbarAl` (Win11Only) in `DesktopPersonalization`.

Not wired yet (honest list): the target laptop's capabilities are not sent in the connect handshake (protocol change on both sides), so `MoveItBrain.Plan` currently only gets the local probe in the wizard; the Pre-Flight card does not yet print `Plan.Decisions`; Auto-mode `Migrated\<drive>` remap is a recommendation the Placement dialog does not pick up by itself; the sleep prevention flag is not yet used (`TurboMode` already holds the PC awake during transfers); Manual Taskbar Left/Centered prompt is not added. Build both editions on Windows before anything else.

### Test checklist
- PC with no Bluetooth: no Bluetooth tick in the wizard, no assistant. Bluetooth switched off: note, no crash.
- Folder with `node_modules`, a `.csproj` project with `bin`/`obj`, a plain folder called `build` or `Cache` in Documents: only the project output is flagged, the plain folders move.
- `Copy of a.docx` identical to `a.docx` is flagged; a different one is not. Empty `.gitkeep` moves.
- Direct build: "Share globally" offers the download, a wrong hash is deleted; Store build: cloudflared inside the package, no download prompt.
- Windows 10 to 11, 11 to 11, 10 to 10: look settings carried, no taskbar blobs.
- `dotnet publish -p:StoreBuild=true`: install on a clean VM (framework dependency from the Store), run WACK, record sizes and cold start.

### Wiring finished (follow-up to the "not wired" list above)
- Handshake: the probe answer now carries Bluetooth state, OS build, CPU arch, screens, DPI and free space per drive (`bt`, `build`, `arch`, `mon`, `dpi`, `drives`). An older Move It sends none of them and ignores them; `DeviceCapabilities.DrivesKnown` is then false and no drive remap is guessed.
- Wizard (when the other laptop is already selected): Bluetooth is hidden when EITHER laptop has no adapter, and the card lists the MoveItBrain reasons (OS route, screens/DPI, CPU arch, drives, power).
- Auto mode placement: no question when "same drives" fits; otherwise `<profile>\Migrated\<old laptop>\<drive>`; the dialog only appears when neither fits or in Manual mode. (The folder is `Migrated\<old laptop name>\<drive letter>`, one level more than the master prompt's `Migrated\<Drive>`, because the Placement engine keeps each sender apart.)
- Manual mode on Windows 11: "Taskbar position" prompt (leave / left / centred), also for a Windows 10 source; it uses the same allow-listed `TaskbarAl` value, so Undo covers it. It only appears when there is something to apply on the desktop look step.
- Sleep: already handled by `Turbo.On()` during every transfer; the Brain's "Power" line only tells the person to plug in.
- The migration report prints the "MoveItBrain blocked X of junk" badge.

## Leftover pass (this change)
- JSON source generation for every on-disk JSON file (`src/Core/AppJson.cs`, 50 sites). Wire frames and the 8 small anonymous-object replies deliberately stay on reflection (see `docs/store/PERFORMANCE.md`).
- Phone app on demand (opt-in with `-p:CompanionApkSha256` + `-p:CompanionApkUrl`), shared hash-checked download routine in `OnDemandBinaries.cs`; the CI lines to switch it on are written down, not applied.
- ARM64: correction to the status above. The Brain already compares CPU types (`DeviceCapabilities.Arch`, `ArchMismatch`, the plan line "only the installer that fits the new CPU is used"). New: ARM64 platform for the direct build; Store stays x64.
- `tools/test_json_sourcegen.py` (10 checks); all 194 Python source tests pass.
- Still open, needs Windows: compile both editions, run `--selftest`, `tools/measure.ps1`, fill the size table, WACK, the manual checklists above, and decide on trimming from real numbers.
