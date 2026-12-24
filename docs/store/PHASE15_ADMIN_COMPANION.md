# Phase 15 - Administrator steps and the companion question

## Decision

**Move It gets no separately installed, always-privileged companion in this phase.** The master prompt allows a companion only if it is genuinely required and separately justified. It is not required:
every administrator step that Move It has (see the table) already works in the Store edition with one Windows administrator question, asked after the person pressed a button and saw a preview.
Nothing is blocked for lack of a helper. What Phase 15 changes is *how* those steps reach administrator rights: through one checked door, `AdminGate` (`src/Updates/AdminGate.cs`).

## Audit: every place that asks Windows for administrator rights

| Step (`AdminOp`) | Tool | What runs as administrator | Direct build | Store edition | Code |
| --- | --- | --- | --- | --- | --- |
| `HibernationSet` | Hibernation, Clean junk | `powercfg.exe /hibernate on` or `off` (a fixed pair of command lines) | Yes | Yes, with permission | `src/Power/Hibernation.cs` |
| `FirewallAllow` | Windows Firewall, Go Global, link choice | PowerShell: remove Move It's own earlier rules, add one narrow rule | Yes | Yes, with permission | `src/Network/FirewallRun.cs` |
| `FirewallRemove` | Windows Firewall | PowerShell: remove Move It's own rules only | Yes | Yes, with permission | `src/Network/FirewallRun.cs` |
| `DiskShrink` | Disks and drives | PowerShell: resize ONE partition (named pipe for the answer) | Yes | Yes, with permission | `src/Disk/DiskRun.cs` |
| `DiskNewDrive` | Disks and drives, migration "One new drive" | PowerShell: make room, create ONE partition, format it | Yes | Yes, with permission | `src/Migration/MigrationPlacement.cs` |
| `BulkInstall` | Bulk app install | PowerShell: one winget batch | Yes | **No** (`BulkElevation`) | `src/Migration/BulkInstall.cs` |
| `DriverInstall` | Driver updater | PowerShell: Windows Update Agent install | Yes | **No** (`DriverInstall`) | `src/Updates/DriverGuard.cs`, `src/Updates/Drivers.cs` |
| `DriverRestore` | Driver updater | PowerShell: put a saved driver back (pnputil, signature checked) | Yes | **No** | `src/Updates/DriverGuard.cs` |
| `DriverCleanup` | Driver updater | PowerShell: remove old driver copies (pnputil) | Yes | **No** | `src/Updates/DriverStale.cs` |

Not part of this table: the many *unelevated* PowerShell / winget calls that only read information. They never ask for administrator rights.

## What changed

- `AdminGate.Start(op, script)` and `AdminGate.Start(op, exe, args)` are the only code that starts something with `"runas"` (with `ElevatedPs`, which only builds the start information). `tools/test_admin_gate.py` fails the build if another file does.
- A step must be a named `AdminOp` from a fixed list. Its edition is checked against the same `StoreEdition` table that hides the tools: in the Store edition the three driver steps and the bulk step refuse to start even if some screen called them.
- A script must look like its step. It must contain the commands that step needs and none of the commands it must never use (a firewall removal cannot create a rule; a shrink cannot delete, format or create a partition; a new-drive step cannot delete or clear a disk). On top of that, no step may run text as code, download anything, switch security off, change services, scheduled tasks, accounts, boot settings or the registry, or start another encoded PowerShell.
- The hibernation step runs only `powercfg.exe` from the Windows system folder, with one of its two fixed command lines. A same-named file from another folder, or any other argument, is refused.
- PowerShell is started by its full path inside System32. Before, the bare name `powershell.exe` was handed to Windows as administrator, which searches several folders.
- The older driver installer (`Drivers.cs`, direct build) no longer writes `install.ps1` into `%TEMP%` and runs it as administrator. It uses the same command-line path as every other step (the Phase 7 change, finished for this file).
- One administrator step at a time: a second step does not start while another one is running (no stacked Windows questions). If Move It cannot read the other step's state, it lets the new step start.
- `%LOCALAPPDATA%\MoveIt\admin-actions.log` (about 64 KB, then one `.old` copy) keeps one line per event: UTC time, step name, outcome (`started`, `cancelled by the person`, `refused`, `busy`, `could not start`). It holds no path and no script text, is never sent anywhere and has no screen.
- Screens, wording and the Windows question are unchanged. Move It never answers, hides or brings forward the Windows question.

## Options considered for a companion

| Option | What it would be | Why not now |
| --- | --- | --- |
| A. One Windows question per step (kept) | Today's design, now behind `AdminGate` | Works in both editions, needs nothing extra to ship, review or update. The person approves each change. |
| B. Helper executable inside the MSIX that Move It starts as administrator | A signed `MoveIt.Admin.exe` in the package | Running a packaged program elevated needs the restricted capability `allowElevation`, which my understanding is that Microsoft must approve for each app. That would add a certification dependency to a Store submission that already carries the 10.2.3 risk. Not verified (see below). |
| C. Separately installed helper or Windows service that stays privileged | Installed next to the Store app, listens for requests | It would be a permanent, local way to gain administrator rights: any program of the same user could try to talk to it. It needs its own installer, signature, update path and removal, and a Store reviewer may read it as an installer for secondary software. It would also give back less than it costs: today every change is confirmed by Windows; with a service the confirmation would have to be rebuilt by Move It. |
| D. Scheduled task or service as a bridge | Task created once with highest rights, started on demand | Same risk as C, and it is a silent system change. Excluded by the rules of this project. |

What a companion would have bought, and what is left open: the Windows question for script steps names "Windows PowerShell", and for hibernation "powercfg", not "Move It". The person still sees a preview inside Move It first, and the question appears only after the button. If a reviewer or tester finds that confusing, the next step is option B, with a narrow fixed list of operations and a Microsoft-approved capability. Not option C.

## When to revisit

- Certification or a tester objects to PowerShell being the program named in the Windows question.
- A step is needed that PowerShell, `powercfg` and the Windows Update Agent cannot do.
- Microsoft documents a supported way for a Store app to start its own packaged helper as administrator without a restricted capability.

A companion, if it ever comes, must: be justified in this file first; take a fixed list of typed operations, never text or a script; check every value again on its own side; run only for the length of one step; ask Windows for permission for every step; and be removed with the app.

## Limits

- `AdminGate` is a second lock behind the code that builds each script. It is not a sandbox: code that already runs inside Move It's own process could build a script that fits a step. It does not protect against that, and no design that keeps the app unprivileged can.
- The marker checks (`Must`, `MustNot`, banned commands) are text checks. They stop mistakes, copy-paste of the wrong script and plain hostile additions; they do not prove a script is harmless.
- The one-at-a-time guard is a convenience. It reads the other step's process; if Windows will not let Move It read it, the guard lets the step start.
- The unelevated PowerShell readers (disk list, driver preflight, driver stale scan) still start `powershell.exe` by name. They run without administrator rights and are left unchanged in this phase.

## Not verified

- Written without a .NET SDK and without internet access. The C# is not compiled and `MoveIt.exe --selftest` (including the new Phase 15 check) has not run. The Python source checks (`tools/test_*.py`) ran and pass.
- The statements about the `allowElevation` capability and about starting packaged programs as administrator come from my understanding of Microsoft's documentation, not from re-reading it for this phase. Re-read "restricted capabilities" and the MSIX elevation documentation before any companion work.
- Whether the Windows question shows "Windows PowerShell" or another name for the full-path start was not observed.
