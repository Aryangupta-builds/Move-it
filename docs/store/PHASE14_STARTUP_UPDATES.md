# Phase 14 - Startup and updates

## Audit

| Part | Direct build | Store edition (before) | Store edition (now) |
| --- | --- | --- | --- |
| Start with Windows | HKCU `Run` value `MoveIt` with `--startup` + `StartupApproved` handling (`src/App/Startup.cs`) | Manifest `windows.startupTask` `MoveItStartup`, `Enabled="false"`, `StartupTask.RequestEnableAsync` / `Disable` | Same, no registry. Not changed |
| Stay in the tray after a start by Windows | `--startup` + tray on = no window (`App.xaml.cs`) | **Broken**: a packaged startup task cannot pass arguments, so `--startup` never arrived and a window opened at every sign-in | Fixed: `StartupActivation.Detect` also reads the Windows App SDK activation kind `StartupTask` |
| Refusal by Windows | One generic sentence | Same generic sentence, although `DisabledByUser` and `DisabledByPolicy` need different answers | `StartupReg.State()` + `Explain`: switched off in Settings (offers to open `ms-settings:startupapps`), blocked by policy, kept on by policy |
| Move It's own update | In-app GitHub updater (SHA-256 + Authenticode publisher) | Nothing: "the Store updates the app" | Move It asks the Store (`StoreContext`), says what it found, installs only after the person confirms |
| Update notification | Winget-based "Update available" (apps) | None | One notification per new Move It version, at most once a day, while Move It runs |
| Background app / driver updates (winget, drivers) | Yes | Not supported | **Still not supported** (reasons below) |

## What changed

- `src/App/StartupActivation.cs`: detects a start made by Windows sign-in in both editions.
- `src/App/Startup.cs`: `StartupState` (`Off`, `On`, `OnByPolicy`, `BlockedByUser`, `BlockedByPolicy`, `Unknown`), `State()`, `Explain()`. `Startup_Toggled` uses them. Only Windows can undo "switched off by the user"; Move It opens the Settings page and never edits Windows' startup flags in the Store edition.
- `src/Updates/StoreSelfUpdate.cs` (new, `StoreFeature.StoreSelfUpdate`): `GetAppAndOptionalStorePackageUpdatesAsync` to discover (read only), `RequestDownloadAndInstallStorePackageUpdatesAsync` to install after the button and a confirmation. An unknown answer (a copy not from the Store, no internet) is shown as "could not ask the Store", never as "up to date".
- `src/Updates/AutoUpdates.cs`: `StoreUpdateTick` on the existing 10-minute timer. It only notifies, and only when notifications are on, Pause is off, no transfer runs, the network setting allows it and a day has passed. It cannot install anything.
- Settings model: `StoreUpdateLast`, `StoreUpdateTold`. No new switch or screen; the existing "Check for updates" row and the existing Notifications / Pause settings are used.
- Test hygiene: in Phase 13 I accidentally removed the `def` line of the Phase 11 Python test (its body ran inside the Phase 13 test). Restored now.

## Why background app and driver updates stay out of the Store edition

- Unattended winget needs no person present, but in the Store edition winget needs the person's agreement in each run (`StoreEdition.WingetConsented`), and policy 10.2.3 (secondary software) is already a certification risk listed in `STORE_EDITION.md`. Running it unattended would remove that consent.
- Drivers install through Windows Update (Phase 6 links to it) and need administrator rights.
- Store apps are updated by the Microsoft Store itself. The Store API lets an app update its own packages (and optional packages), not other apps. Move It links to Store > Library for those (Phase 5).
- A Store app has no Run key and Move It registers no background task, so its checks happen only while it runs (startup + tray). The manifest was not changed.

## Limits

- The Store may refuse the download-and-install call for a package that was not installed from the Store (sideloaded test builds); the person then sees the "could not finish" sentence.
- Windows may close Move It to apply the update; the confirmation says so.
- Notification delivery depends on the person's Windows notification settings.
- Not compiled and not run against a real Store or a real sign-in (no .NET SDK here). Re-read Microsoft's `StoreContext` documentation before submission, especially for the dialog behaviour of the download-and-install call.
