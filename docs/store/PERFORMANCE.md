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

## v2.0.0 audit: UI smoothness, start-up and memory (Phase 3)
Checked by reading the code. **Nothing here was measured or built on Windows yet**: fill in the numbers table above with `tools/measure.ps1` (before = the previous tag, after = this build) and tick the boxes below by hand.

| Area | Finding | Result |
|---|---|---|
| Sync-over-async on the UI thread | `.GetAwaiter().GetResult()` appears only in `--selftest` (`App.xaml.cs`), `Startup.cs` (`Task.Run` first), `LogoQr.Png` (non-UI callers only) and winget / PowerShell helpers that are always called from `Task.Run` (`AppSourceUi`, `AndroidMigration`, `MigrationPlacement`). | No change needed; `tools/test_ui_startup.py` keeps it that way. |
| Start-up | The first log line of the update scheduler did a file lookup and a disk write inside the window constructor. | Moved to the thread pool (`AutoUpdates.cs`). |
| Start-up | `FolderAuto.StartAll`, `RecoverIncoming`, the What's new notice and the Nearby beacon already run after or off the first frame. | Already fine. |
| Start-up | The secondary pages (`BuildLinkPage`, `BuildSharePage`, `BuildExplorerPanel`, `BuildNearbyPage`, `BuildSendReceiveFlow`) are still built in the constructor. `FitLayout` and `ShowPage` use their fields, so building them lazily needs a build and a click-through on Windows first. | **Open, not changed.** |
| Lists | Transfer history, file lists, selection, nearby devices and software lists are `ListView` / `GridView` with a bounded height, so they virtualize. The cleanup screens show summaries, not one row per file. | Already fine. |
| Progress updates | The one-stream sender and the chunked sender follow `Tuning.UiMs` (200 ms, 500 ms on a weak PC). The chunked receiver still reports every 200 ms (its signature has no `AdaptiveSession`). | Sender done in Phase 2; receiver open (low). |
| Timers and shutdown | On a real close the window only stopped the share, the tray and the receiver. The update scheduler timer, its cancellation source, the schedule timer, the receive poll timer, the Nearby beacon and the memory-trim timers kept going until the process ended. | All stopped in `MainWindow.Closed`. A close that only hides to the tray does not come here, so tray mode is unchanged. |
| `cloudflared.exe` | Stopped by `ShareStop` / `StopRxTunnel`; `QuickTunnel.KillStale` removes a leftover copy of the pinned binary at the next start. | Already fine. |
| Windows Share target (Store) | `ShareTargetIntake.Read` waits up to 15 s on the UI thread for `GetStorageItemsAsync`. A slow cloud-only item can freeze the window at launch. | **Open, not changed** (Store-only code; fix it together with a Store-build run of the Share sheet). |
| Store slim settings | `PublishReadyToRun`, `SatelliteResourceLanguages=en`, `DebugType=none`, `DebugSymbols=false`, no trimming. | Already on; checked by `tools/test_store_slim.py`. |

### Check by hand (needs Windows)
- [ ] Cold start and idle memory with `tools/measure.ps1`, before and after, filled into the table above.
- [ ] 100%, 150% and 200% screen scale: no clipped text on Home, Send, Receive, Settings.
- [ ] Keyboard only: Tab reaches every button on those pages and the focus rectangle is visible.
- [ ] High contrast (Aquatic, Desert, Night sky): text and buttons stay readable.
- [ ] Close the window, wait 10 s: no `MoveIt.exe` or `cloudflared.exe` in Task Manager. Repeat after starting a link share.
