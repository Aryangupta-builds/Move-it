# Phase 7: disk management (Store edition)

| Part | How | Needs |
|---|---|---|
| Disk / volume list (size, style, SSD/HDD, bus, health, free space, unallocated space) | `src/Disk/DiskInventory.cs`: Windows Storage provider (`root\Microsoft\Windows\Storage`) read through COM, no PowerShell | nothing |
| Make a drive smaller | `DiskPlanner` (rules) + `ShrinkRunner` (`src/Disk/DiskRun.cs`) | preview, backup box, one Windows administrator question |
| Make a new drive (unallocated space or shrink) | `DiskPlanner.ProposeNew` + `PartitionRunner` | same |

Safety: only NTFS, BitLocker clearly off, never recovery/system partitions, offline/read-only disks refused, the drive keeps a reserve, only the new empty partition is formatted, nothing is deleted. The elevated script is re-checked by Windows cmdlets before any change.
Elevation: Move It never runs as administrator by itself. The script is passed with `-EncodedCommand` and the result returns through a named pipe (no files in `%TEMP%`).

## Honest status
- Not compiled or run: no Windows/.NET machine was available. Build and `MoveIt.exe --selftest` first.
- Store policy: 10.2.8 requires supported methods and user consent for changing Windows settings; the consent screens exist. Launching an elevated child on a button press is not explicitly confirmed by a Microsoft document I found. If certification objects, set `DiskChange` Store state to `NotSupported` in `StoreEdition.cs`.
- Smallest shrink size is unknown without administrator rights in the list view; the elevated step checks it.
- Hibernation is Phase 8: see `PHASE8_HIBERNATION.md`.
- Partitions without a drive letter (EFI, recovery, reserved) are listed, read-only; they can never be shrunk or touched.
- `MoveIt.exe --selftest` has a Phase 7 check (`src/Disk/SelfTestDisk.cs`): reader words, shrink / new drive limits, refusals, script safety, Store gate. It needs a build first.
