# Store edition: size and speed

## Changed
ReadyToRun, English-only .NET resources, no debug files (`-p:StoreSlim=false` turns these off to compare). No trimming.

## Numbers (fill in; none measured yet)
| | StoreSlim=false | Normal Store build |
|---|---|---|
| Folder size (CI log) | | |
| MSIX size (CI log) | | |
| Cold start (`tools/measure.ps1`) | | |
| Idle memory (`tools/measure.ps1`) | | |

## Certification: check by hand
- [ ] Install the signed MSIX, open, close, uninstall: nothing left running.
- [ ] No crash or freeze on start with the internet off.
- [ ] Works at 100%, 150% and 200% screen scale, keyboard only, and high contrast.
- [ ] Tiles, splash and Store logo look right.
- [ ] Privacy policy link is in Partner Center; `runFullTrust` is explained in the certification notes.
- [ ] Windows App Certification Kit passes (CI runs it on release tags; record it in `WACK_RESULTS.md`).
