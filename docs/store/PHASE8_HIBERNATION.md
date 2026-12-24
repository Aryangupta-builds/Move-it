# Phase 8: hibernation (Store edition)

| Part | How | Needs |
|---|---|---|
| State (on / off), hibernation file size, Fast Startup setting | `src/Power/Hibernation.cs` (`HibernationReader`): `GetPwrCapabilities` (powrprof.dll), read-only registry values `HibernateEnabled` and `HiberbootEnabled`, size of `hiberfil.sys`. No PowerShell, no powercfg | nothing |
| Turn hibernation on / off | `HibernationRunner.SetAsync`: starts `%SystemRoot%\System32\powercfg.exe` with the fixed argument `/hibernate on` or `/hibernate off` (`runas`) | preview, one Windows administrator question |
| Page | `src/Power/HibernationUi.cs`: More features > Drives and disks > Hibernation, also in the command palette. Same tool page, dialogs and buttons as the rest of the app | |
| Clean junk button "Turn off hibernation" | `CleanHibernation.SetAsync` now calls the same runner and shows Windows' real answer | same |

## Safety
- Move It never runs as administrator by itself and never asks Windows for it before the person confirmed the preview.
- The elevated command line is two constant strings. No script, no value from another device or from the page reaches it, nothing is written to `%TEMP%`, and Move It writes no registry value.
- "Done" is shown only after the setting was read back and equals what was asked. A failed exit code gives "Windows did not accept the change"; an exit code 0 with no visible change gives "the setting did not change". A cancelled Windows question gives "Nothing was changed".
- Already in the requested state: no administrator question, "Nothing was changed".
- Fast Startup is not changed by Move It (it is a separate Windows setting; the page says where). The page warns that turning hibernation off stops Fast Startup.

## Limits (honest)
- Hardware support: Windows has no reliable "this PC cannot hibernate" flag while hibernation is off, so Move It does not guess. When it is on, it works. When it is off, Windows decides on the request and Move It reports its answer (virtual machines and organisation policy can refuse).
- Store policy: 10.2.8 requires supported methods and user consent for changing Windows settings; the preview and the Windows question are the consent. Launching an elevated system tool on a button press is not explicitly confirmed by a Microsoft document I found (same open point as Phase 7). If certification objects, set `Hibernation` Store state to `NotSupported` in `StoreEdition.cs`: the tile then explains itself and the code refuses.
- Not compiled or run: no Windows/.NET machine was available. Build and `MoveIt.exe --selftest` first (new check: "Hibernation (Phase 8)"). `python -m unittest tools/test_store_features.py` passes (source checks).
- Not added on purpose: reduced / full hibernation file type, hibernate button in the Start menu. They are not in the Full Edition either.
