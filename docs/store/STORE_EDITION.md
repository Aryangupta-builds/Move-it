# Move It: Store edition vs Direct build

The Microsoft Store edition is built with `-p:StoreBuild=true` (compile symbol `STORE_BUILD`). The signed direct installer keeps every feature.
The list of left-out features lives in one place in code: `StoreFeature` / `StoreEdition.Blocked` in `src/App/StoreEdition.cs`
(`MoveIt.exe --selftest` checks the code side: the direct build allows every feature, the Store edition blocks each one and explains it in plain words. Keep this table in step by hand).

## Feature matrix

| Feature | Direct build | Store edition | Why it differs |
|---|---|---|---|
| File and folder transfer (PC to PC, phone to PC) | Yes | Yes | |
| Migration (supported data) | Yes | Yes | |
| Local Chat, Web Chat | Yes | Yes | Security rules unchanged (remote access off by default, time-boxed, allowlist, sealed vault) |
| Cleanup, junk, duplicates, storage manager | Yes | Yes | |
| Backup and restore, Folder Sync, scheduled transfers | Yes | Yes | |
| Local share link (own network) | Yes | Yes | |
| Updates | In-app check against GitHub, SHA-256 + Authenticode publisher check | Microsoft Store updates | The in-app updater is switched off (`StoreFeature.GitHubUpdater`) |
| Start with Windows | HKCU `Run` value | Manifest `StartupTask` (`MoveItStartup`) | No registry write |
| Explorer right-click menu, "Send to" | Yes (installer) | No | A packaged menu needs a separate shell-extension component |
| Firewall rule / port exclusion (`netsh`) | Installer, with administrator permission | No | Windows shows its own firewall prompt for a Store app |
| Share globally (internet link, cloudflared) | Yes | No | Would download and run a third-party program |
| Auto updater for apps (winget) | Yes | No | Installs and runs other software |
| Auto updater for drivers (maker apps) | Yes | No | Administrator permission and third-party installers |
| Automatic updates in the background | Yes | No | Same as the two above |
| Restore apps from the old laptop (winget install, lookups) | Yes | No | winget is never started in the Store edition |
| New drive / disk shrink, hibernation file | Yes | No | Administrator permission |
| Phone app APK in the package | Yes | No | The Store edition points to Google Play instead |
| Uninstall feedback (optional) | Yes | No | It is part of the direct installer's uninstaller; Windows removes a Store app silently |

In the Store edition each left-out tool stays visible and explains itself in plain words ("Not in the Store edition ... the direct download has it").
It never shows an error. Wording: `StoreEdition.Explain`.

## What is verified and what is not (honest status)

- Verified here: the gating table, the manifest template (XML, capabilities, StartupTask id) and the manifest renderer pass `tools/test_*.py`.
- NOT verified yet (no Windows machine in the authoring environment): C# compile of the Store symbol paths, `MoveIt.exe --selftest` / `--smoketest` for the Store edition,
  the MSIX build, the Windows App Certification Kit, and the runtime checks in `MSIX_VERIFICATION.md`. CI runs the first three on every build (job `store`);
  the rest is manual.

## Update choice (decision recorded)

Store edition updates come from the Microsoft Store, not GitHub. Trade-off: the Store reviews each release (slower, fewer surprises, no installer download
inside the app, no SmartScreen), while the direct build updates the moment a signed release is published. The direct build keeps its own signature-checked updater.
