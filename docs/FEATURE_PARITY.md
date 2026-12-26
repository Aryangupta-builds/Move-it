# Move It: one product, two distribution channels

Audit and status of the Store / GitHub parity work. Source of truth in code: `StoreFeature` and `StoreEdition.Table` in `src/App/StoreEdition.cs`.
Status words used below: **Implemented** (source changed), **Tests pass** (`tools/test_*.py`, run here), **Needs Windows build** (C# not compiled in the authoring environment, no .NET SDK),
**Needs Store certification**, **Needs physical Windows testing**.

## Audit result (from the source, not from the old documents)

Both editions already shared one code base, one UI, one transfer engine and one settings file. Phases 6 to 15 had moved disk changes, hibernation, firewall, Explorer menus and global
sharing into both editions. What still differed was a handful of rows in the gating table, one hard-coded rule in `AndroidApp.cs`, one csproj line, and the About page.

## Unified feature matrix

| Feature | GitHub (direct) | Microsoft Store | Status |
|---|---|---|---|
| PC-to-PC, phone-to-PC, folder, large files, history, resume, encryption | Yes | Yes | Same code (audited) |
| Backup, restore, Folder Sync, scheduled transfer | Yes | Yes | Same code (audited) |
| Storage Manager: junk, duplicates, organizer, disk info | Yes | Yes | Same code (audited) |
| Local and global sharing | Yes | Yes | Same code; Store ships the pinned `cloudflared` |
| Installed apps scan, restore, batch install of the old laptop's apps | Yes | Yes (after the winget agreement) | Same code |
| Popular apps list and install from it | Yes | **Yes (was No)** | Implemented (gate removed). Tests pass. Needs Windows build, Needs Store certification |
| One UAC question for a whole install list (`BulkElevation`) | Yes | **Yes (was No)** | Implemented. Needs Windows build, Needs physical Windows testing |
| App update discovery and user-controlled updates | Yes | Yes (after the winget agreement) | Same code |
| Automatic updates in the background (`AutoUpdates`) | Yes | **Yes (was No)** | Implemented. Store asks for the winget agreement when "Update my apps" is switched on and remembers it (`WingetConsent`); no consent, no winget. Needs Windows build, Needs physical Windows testing |
| Driver scan, versions, official maker links | Yes | Yes | Same code |
| Driver install via Windows Update, restore, old-copy cleanup (`DriverInstall`) | Yes | **Yes (was No)** | Implemented. Same `AdminGate` step and Windows administrator question as the direct build. Needs Windows build, Needs physical Windows testing |
| Maker-app install through winget (NVIDIA/Intel app) | Yes | **Yes (was No)** | Implemented. Waits for the winget agreement. **Needs Store certification** (policy 10.2.3) |
| Disk shrink / new drive, hibernation, firewall rule | Yes | Yes | Same code (earlier phases) |
| Explorer: Share with MOVE IT, Organize this folder | Yes | Yes | Same behaviour; shell DLL declared in the manifest |
| Phone app APK in the package and served from the laptop | Yes | **Yes (was No)** | Implemented: csproj no longer strips it; `AndroidApp.Pick` ignores the edition. The Store CI job now downloads the signed APK for releases, like the direct job (`build.yml`) |
| About page, version, description | Same | Same | Implemented: the "Full version" / "limited Store edition" text and link are gone |
| Settings: Liquid glass switch, OLED switch, self-check | Yes | Yes | Implemented (this session) |

## Unified in this pass (Popular apps, consent, Explorer menu, small UI differences)

| Item | Before | Now |
|---|---|---|
| winget agreement | Store only | Both editions ask once ("Use Windows Package Manager?"), remembered in settings. Someone who had already switched on automatic app updates counts as agreed |
| `restore_apps.bat` in the transfer folder | Direct only; accepted package terms by itself | In neither edition (it bypassed the consent). "Install and restore apps" does the job and asks first |
| "Open winget in a window" link in the app updater | Direct only | Both, behind the same agreement |
| Driver tile text, migration summary line | Different per edition | One text |
| Explorer menu entries | Direct had 3, Store 4 | Both have Locally / Globally / Send to a device / Organize |
| Driver list, Windows Update driver scan, disk details | Direct: PowerShell. Store: native Windows APIs | Native Windows APIs in both (PowerShell readers deleted) |
| Accessory brand detection (keyboard, mouse, headset makers) | Direct: automatic. Store: pick by hand | Automatic in both (`GearScan.GearFromInventory`, same vendor tables) |

Needs Windows build, Needs physical Windows testing (first run of the new agreement dialog in the direct build).

## What still differs (and why)

1. **Updates.** GitHub: signed installer plus the in-app updater. Store: Microsoft Store updates, with Move It asking the Store and installing only after a button press. An in-app updater must not change an MSIX package. Legitimate packaging difference.
2. **Start with Windows.** Registry `Run` value (direct) vs manifest `StartupTask` (Store). Same setting, same behaviour for the person.
3. **Uninstall feedback.** Part of the direct installer's uninstaller; Windows removes Store apps silently.
4. **"Popular apps" list: now shown in both editions (was hidden in Store).** The gate (`CatalogShown`, `ShowAppCatalog`, `BulkPlan.AllowedInEdition`) is gone; one list, one install path, winget agreement first. **Needs Store certification** (policy 10.2.3 / 10.2.4 risk). If rejected, remove the list from both editions.
5. **"Send to > Move It" shortcut (the only Explorer difference left).** Both editions now have the same right-click menu: Share with MOVE IT > Locally / Globally / Send to a device / Organize (the direct installer gained the "Send to a device" entry). The legacy Send to *folder* shortcut stays in the direct build only: a Store app cannot add it (AppData writes are virtualized; the `unvirtualizedResources` restricted capability needs Store approval and would leave the shortcut behind on uninstall). The Store has the Windows Share target instead. Same action, same result. Needs physical Windows testing.

## Still to do before claiming full parity

- Build both editions on Windows (`dotnet build`, `-p:StoreBuild=true`) and run `MoveIt.exe --selftest`. Nothing here was compiled.
- Store CI job: the new download step runs only for release tags; a non-release Store build has no APK and falls back to the official download page.
- Run the Windows App Certification Kit and submit; confirm the reviewers accept winget maker-app installs and the bundled APK.
- Physical testing on Windows: UAC for bulk install and driver install, consent remembered across restarts, Liquid glass off/on, QR receive without the extra question.

## Final report (this pass)

**Restored to the Store edition:** Popular apps list and installs from it; automatic accessory detection in the driver tool; the phone app check in CI no longer fails a Store package that contains the APK (it used to).
**Removed from both editions:** `restore_apps.bat` (accepted package terms without asking); the PowerShell readers for drivers, Windows Update driver search, disk details and accessories.
**Common alternative implementations:** native SetupAPI / Windows Update Agent / storage-provider readers in both editions; one winget agreement dialog in both; one Explorer menu (registry in Setup, manifest + `MoveItMenu.dll` in Store).
**Legitimate packaging differences left:** own-update channel (GitHub updater vs Microsoft Store, `StoreSelfUpdate`); start with Windows (Run key vs `StartupTask`); Explorer menu registration route; Send to *folder* shortcut (Setup only; Store has the Windows Share target); uninstall feedback; Store build is R2R/slim (size only).
**Edition checks left in code:** `StoreEdition.IsStore` is used only for the update channel and `#if STORE_BUILD` (startup task, share-target activation, Store self-update). Feature table: every row is Full or NeedsPermission in both editions except `ExplorerSend` (Store: Partial, see above) and `GitHubUpdater` (Store: NotSupported, by design).

| Status | Items |
|---|---|
| Implemented | everything above |
| Python source tests | 20 suites pass (`tools/test_*.py`), they read the C# as text |
| Build verified | **none**: no .NET SDK in the authoring environment. Run `dotnet build` and `-p:StoreBuild=true` |
| Requires Store certification | winget use (policy 10.2.3/10.2.4), Popular apps list, "Open winget in a window", bundled APK, disk / hibernation / firewall / driver elevation |
| Requires physical Windows testing | native readers in the Setup build, first-run winget agreement in Setup, UAC flows, Explorer menu (both), Share target |
