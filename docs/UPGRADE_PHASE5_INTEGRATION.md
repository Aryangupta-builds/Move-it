# Upgrade Phase 5: cross-platform integration

Status: **written, not compiled, not run.** Checked by source checks only: `python -m unittest tools/test_phase5_integration.py`.

## What was audited
| Integration point | Finding | Action |
|---|---|---|
| Sender / Receiver redesign -> transfer engine (Windows: `SendFilesUi.cs` -> `SpFind` -> `OpenNearby`; Android: `SendSelection` -> `SendDiscoverUi`) | Phase 1 only changed presentation; the hand-off calls are the original ones | None needed |
| Settings search -> real settings (both platforms) | Catalog entries are checked against real rows; Phase 3 and 4 entries (Sync groups, Permission setup) are present | None needed |
| Explorer "Sync Selected Folders" -> running Move It (Windows) | Launch switches and pipe hand-off reach `QueueSync`. **Gap:** while a transfer, a dialog or another tool page was open, the selected folders were dropped with a "try again" toast | Fixed, see below |
| Sync management -> app | Reachable from Settings > Sync, Utilities and the pair dashboard | None needed |
| Android onboarding -> main app | Closes onto the already-built Home; share / pairing launches are handled first | None needed |
| Android permission state across the app | **Gap:** the setup screen only knew about requests it made itself. A camera refusal in the QR scanner was seen as "never asked", so it offered Allow instead of Open settings. The QR flow itself gave no way to Settings | Fixed, see below |
| Manifest / dependencies | Permission list is identical to the original tree; no Compose, no new library | None needed |
| Store vs direct edition | Store uses the manifest verb + `MoveItMenu.dll`; direct uses the `Directory\shell` verb. Both end in the same `--sync` launch path. No edition-specific code was added in this phase | None needed |

## Changes
- **Windows, `SyncGroupUi.QueueSync`:** if Move It is busy (`Sending`, `dialogOpen`, `toolBusy`) the folders stay queued and a "Folder Sync is waiting" toast is shown; the setup page opens as soon as Move It is free (checked every second, up to 30 minutes). A newer selection takes over without losing earlier folders (the queue is cleared only when the page opens). If the page is already open the folders still join it. After 30 minutes the queue is dropped with a message.
- **Android, one permission record:** `MainActivity.onRequestPermissionsResult` now calls `OnboardingUi.noteResult` first, which stores every refusal as `ob_asked_<permission>`. The setup screen therefore correctly shows **Open settings** for a permission Android will no longer ask for, whichever screen asked first (QR scanner, notifications, hotspot, migration).
- **Android, QR flow:** when Camera is refused and Android will not show its question again, a sheet offers **Open settings** or typing the code instead. The existing messages and the typed-code path are unchanged.
- `tools/test_folder_sync_groups.py` was updated for the new busy handling.

## Limitations
- Nothing was compiled or run; the busy-wait and the permission flows are untested on real devices.
- A transfer running for more than 30 minutes drops a queued folder selection; the person must use Sync Selected Folders again.
- Windows and Android differ by design: Android has no folder sync and no Explorer. No feature was faked to hide that.
