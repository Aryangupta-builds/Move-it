# Move It: Store edition vs Direct build

The Microsoft Store edition is built with `-p:StoreBuild=true` (compile symbol `STORE_BUILD`). **It is the same product as the direct installer: one code base, one feature set.** See `docs/FEATURE_PARITY.md` for the audit and the unified matrix; this page keeps the Store-specific detail.
The gating table lives in one place in code: `StoreFeature` / `StoreEdition.Table` in `src/App/StoreEdition.cs`. Since the parity work only the update channel (`GitHubUpdater`) is off in the Store edition; the one remaining content difference is the generic "Popular apps" list (see below).
(`MoveIt.exe --selftest` checks the code side: the direct build allows every feature, the Store edition blocks the tools listed below. Keep this table in step by hand).

## Feature matrix

| Feature | Direct build | Store edition | Why it differs |
|---|---|---|---|
| File and folder transfer (PC to PC, phone to PC) | Yes | Yes | |
| Migration (supported data) | Yes | Yes | |
| Cleanup, junk, duplicates, storage manager | Yes | Yes | |
| Backup and restore, Folder Sync, scheduled transfers | Yes | Yes | Phase 12: same code in both editions, no feature gate. Extra safety: a backup never copies a backup, a full drive stops the run with one sentence. Details: `docs/store/PHASE12_BACKUP.md` |
| Local share link (own network) | Yes | Yes | |
| Updates | In-app check against GitHub, SHA-256 + Authenticode publisher check | Microsoft Store updates | The in-app updater is switched off (`StoreFeature.GitHubUpdater`) |
| Start with Windows | HKCU `Run` value (`--startup`) | Manifest `StartupTask` (`MoveItStartup`), off until the person switches it on | No registry write. Phase 14: a start by Windows is recognised as a StartupTask activation (a packaged startup task cannot pass `--startup`), so the tray option works; a refusal by Windows is explained (switched off in Settings / by policy) with a link to Settings > Apps > Startup. Details: `docs/store/PHASE14_STARTUP_UPDATES.md` |
| Move It's own update | In-app check against GitHub, SHA-256 + Authenticode | Microsoft Store: Move It asks the Store (once a day while it runs, one notification per version) and installs only after a button press | Phase 14 (`StoreSelfUpdate.cs`). Move It downloads no installer. Details: `docs/store/PHASE14_STARTUP_UPDATES.md` |
| Explorer right-click menu "Share with MOVE IT" > Locally / Globally | Installer (registry) | Yes (`shellext/MoveItMenu.cpp`, declared in the manifest) | Not yet tested on Windows |
| Explorer: "Send to a device" (the Store edition's "Send to > Move It") | Installer's Send to shortcut | Partly: menu entry "Share with MOVE IT > Send to a device (laptop or phone)" and the Windows Share button (manifest `windows.shareTarget`, files and folders only) | Phase 10: a packaged app cannot add a real Send to shortcut (new files under AppData go into the package), so the item is not in the Send to submenu. Details: `docs/store/PHASE10_EXPLORER.md` |
| Explorer: "Organize this folder" (right-click a folder) | Installer (registry, `Directory\shell`) | Yes (menu command, shown only for one folder) | Phase 10: opens the Folder Organizer with that folder chosen. Nothing moves until the person previews and presses "Sort now" |
| Windows Firewall: state, Move It's rule, allow Move It, remove Move It's rules | Installer (own rule) / button / tool | Yes, with permission | Phase 9: read through Windows' firewall interface (no netsh); one narrow rule (inbound, this program, private network, local subnet only; public only if ticked) added or removed with Windows' own firewall commands after a preview and one Windows administrator question; only Move It's own rules are touched; result read back. No more "restart as administrator". Details: `docs/store/PHASE9_FIREWALL.md` |
| Share globally (cloudflared) | Yes | Yes, only when the bundled file is the pinned one | Phase 13: ships inside the package, nothing downloaded; started only if its SHA-256 equals the value pinned in `tools/cloudflared.pin` (built into the assembly), otherwise the screens say why. Cloudflare quick tunnels are documented as testing / development only, so review risk stays. Details: `docs/store/PHASE13_GLOBAL_LINK.md` |
| Auto updater for apps (winget) | Yes | Yes, with permission | Hidden and silent after the winget agreement, one row per app in Move It (no winget window per app). Store apps update through the Microsoft Store (see docs/APP_UPDATER.md). Certification risk (10.2.3) remains |
| Driver tools: device list, driver versions / dates / providers, device problems, Windows Update driver check, official maker links | Yes | Yes (read only) | Phase 6: native SetupAPI list + direct Windows Update Agent search, no PowerShell, no administrator. Details: `docs/store/PHASE6_DRIVER_TOOLS.md` |
| Driver install (Windows Update), restore, old driver copy cleanup, maker-app install (winget) | Yes, with Windows administrator question | Yes, same code and same question | Parity work: the steps already ran through the shared `AdminGate`; the Store table entry was the only restriction. Windows Update is the driver source; the maker-app step waits for the winget agreement. Needs Store certification review (10.2.3 for maker apps) and a Windows test. |
| Automatic updates (apps, drivers, junk) | Yes | Yes | Same scheduler. Store: turning on "Update my apps" first asks for the winget agreement, which is remembered (`WingetConsent` in settings); without it the scheduler skips the app step and says why. Nothing runs while Move It is closed. |
| Bulk app install | Old laptop's apps and "Popular apps"; one UAC prompt for the list | Old laptop's apps; one UAC prompt for the list (same `AdminOp.BulkInstall`). "Popular apps" is shown (see decision below) | The only remaining content difference. Store policy 10.2.3 (no bundleware: do not offer to install other makers' software). Owner decision needed. |
| Disks and drives: disk list, make a drive smaller, make a new drive | Yes | Yes, with permission | Phase 7: native disk list (no PowerShell), preview + backup box, then one Windows administrator question. Details: `docs/store/PHASE7_DISK_MANAGEMENT.md` |
| Hibernation: state, hibernation file size, Fast Startup, turn on / off | Yes | Yes, with permission | Phase 8: state read natively (no powercfg, no PowerShell); the change runs Windows' own `powercfg /hibernate on|off` after a preview, behind one Windows administrator question, and is reported only after it was read back. Details: `docs/store/PHASE8_HIBERNATION.md` |
| Administrator steps (all of the above that ask Windows for permission) | One Windows question per step | Same, in the Store edition for hibernation, firewall and drive changes | Phase 15: every step starts through one checked door (`AdminGate`): a fixed list of steps, the edition table is checked again in code, a script must match its step and may not download, run text as code, switch security off or change services / tasks / accounts, `powercfg` only from System32 with a fixed command line, PowerShell by its full path, one step at a time, a short local record. **No separately installed privileged companion**: not required, and a permanent helper would be a new way to gain administrator rights. Details and the options considered: `docs/store/PHASE15_ADMIN_COMPANION.md` |
| Phone app APK in the package | Yes | Yes | Same file, same one-time link served from the laptop. It is Move It's own app, not third-party software. |
| Getting the Android app onto a phone ("No, I need the app") | One-time link served from this laptop (no internet) | Same. The official page is used only when a copy has no APK file | Parity work: `AndroidApp.Pick` no longer looks at the edition. |
| Uninstall feedback (optional) | Yes | No | Part of the direct installer's uninstaller; Windows removes a Store app silently. Genuine packaging difference. |

Left-out tools are not shown in the tool list. No tool needs "Run as administrator" any more: changes ask Windows for permission once, after a preview.

## What is verified and what is not (honest status)

- Verified here: the gating table, the manifest template (XML, capabilities, StartupTask id) and the manifest renderer pass `tools/test_*.py`.
- NOT verified yet (no Windows machine in the authoring environment): C# compile of the Store symbol paths, `MoveIt.exe --selftest` / `--smoketest` for the Store edition,
  the MSIX build, the Windows App Certification Kit, and the runtime checks in `MSIX_VERIFICATION.md`. CI runs the first three on every build (job `store`);
  the rest is manual.

## Update choice (decision recorded)

Store edition updates come from the Microsoft Store, not GitHub. Trade-off: the Store reviews each release (slower, fewer surprises, no installer download
inside the app, no SmartScreen), while the direct build updates the moment a signed release is published. The direct build keeps its own signature-checked updater.

winget rule: every winget start checks `StoreEdition.MayRunWinget`, so nothing runs before the person agreed. Audit: `CERTIFICATION.md`.
