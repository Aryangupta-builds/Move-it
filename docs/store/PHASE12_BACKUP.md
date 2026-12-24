# Phase 12: Backup, Restore, Folder Sync and Folder Organizer in the Store edition

Status: implemented in source. Not compiled or run here (no Windows machine). Checks: `tools/test_store_features.py`, `MoveIt.exe --selftest`.

## Audit result

None of these tools is switched off in the Store edition and none needs to be: a full-trust packaged app reads and writes the folders the person picks, with the person's own rights. The code has no `STORE_BUILD` branch in `src/Backup`, `src/Sync` or `src/Cleanup/Folder*.cs`. Phase 12 therefore checked each wish against the code instead of adding a gate.

| Wish | What the code already does | Gap | Action |
|---|---|---|---|
| User-selected source and destination | Pickers everywhere; `BadSyncFolder` refuses drives, the whole profile, system and app folders | none | none |
| Accurate status | Backup `Result` counts copied / skipped / in use / failed / verify-bad; "complete" only if all are zero | none | none |
| Duplicate protection | Drive backup resumes by SHA-256 and skips identical files; restore leaves identical files alone | none | none |
| Safe overwrite | Restore keeps a different existing file and writes the copy as "(restored)" unless the person chose replace; sync replaces only through a plan and keeps the old version in `.moveit-sync-trash` | none | none |
| Error recovery | Copies go to `.part` / `.moveit-restore` temp files, are verified by SHA-256, then moved into place; manifest saved every 15 s; a re-run continues | A full drive failed every remaining file one by one and was reported as "in use" | Fixed: stops at once with one sentence |
| No accidental deletion | Sync deletes nothing unless ticked, then moves to `.moveit-sync-trash`; the Organizer previews and can undo | none | none |
| No recursive copy loops | Sync refuses one folder inside the other (whole folder names compared). Drive backup did not guard against copying its own `MOVE IT Backup` folder (for example when a whole drive or a folder holding earlier backups is chosen) | Yes | Fixed: Move It's own backup folders are left out of the count and the copy; a source inside the backup target is refused |
| Large files | 64 KB to 1 MB streaming, no whole-file reads; FAT32 warning before the run | none | none |
| Permission-aware | Access denied is counted and listed per file, never fatal for the run | none | none |

## What changed

- `src/Backup/BackupGuard.cs` (pure): `IsOwnBackup`, `IsUnder`, `SourceProblem`, `IsDiskFull`, and `Check()` for `--selftest`.
- `src/Backup/DriveBackupEngine.cs`: Measure, MeasureLive and Run skip Move It's own backup folders (looked for only below the chosen folder, so a chosen folder that happens to sit inside a folder with that name still works); a chosen folder inside the target is reported and skipped; a disk-full error stops the run, counts one failure, says `BackupGuard.DiskFullText`, and the backup stays "not complete" so it is continued next time.
- `src/Backup/Backup.cs`: `BackupService.Create` never copies files that lie inside its own backup folder.
- `src/App/SelfTestStore.cs`: runs `BackupGuard.Check()`.

## Not changed on purpose

- No new UI. The existing result lists already show the problem lines.
- Sync, Restore and the Folder Organizer: reviewed, nothing to fix.
- Running a backup, restore or sync is never silent: each starts from a button after a preview or summary.
