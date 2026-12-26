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


## Size plan: 120 MB to under 55 MB (written, NOT built or measured: no .NET SDK was available)
Where the size comes from (by reading the project; confirm with a `dotnet publish` folder listing): the self-contained .NET runtime, the bundled Windows App SDK runtime, the Windows SDK projection (`Microsoft.Windows.SDK.NET.dll`, large once ReadyToRun compiled) and `cloudflared.exe` (about 40 MB, added by CI into `Companion\`).

| Change | Edition | Expected effect | Risk / how to check |
|---|---|---|---|
| `WindowsAppSDKSelfContained=false` (Store installs `Microsoft.WindowsAppRuntime` once) | Store | largest single saving in the package | MSIX must list the framework dependency; install on a clean VM. `-p:StoreFrameworkDependent=false` reverts. |
| ReadyToRun excludes `Microsoft.Windows.SDK.NET.dll` | Store | tens of MB less | cold start with `tools/measure.ps1` must stay within 300 ms of before. |
| `cloudflared.exe` not bundled, downloaded once on first "Share globally" (`OnDemandBinaries.cs`, SHA-256 + version pinned in `tools/cloudflared.pin`) | Direct | about 40 MB less | Store keeps it INSIDE the package: Store policy does not allow an app to download a program and run it. |
| `DebugType=none`, English-only satellites for every Release build | Both | small | none |
| PNG assets recompressed losslessly (pixel-identical, verified) | Both | about 30 KB only: the assets are not the problem | none |

Not done on purpose:
- `PublishSingleFile`: unpackaged WinUI 3 / Windows App SDK apps do not support it.
- `PublishTrimmed`: WinUI / WinRT marshalling and the 57 reflection-based `JsonSerializer` calls make it unsafe without a full click-through. `-p:TrimExperiment=true` (partial trim) exists for measuring only; `tools/test_store_slim.py` fails if it is ever on by default. JSON source generation was not started for the same reason: it touches 57 call sites and gives nothing until trimming is proven.
- Android APK on demand: there is no hosted, pinned release asset (URL + SHA-256) to download from yet. Add a pin file like `cloudflared.pin` first.

Fill in (needs Windows): folder size, MSIX size, cold start, idle memory, before (`-p:StoreSlim=false -p:StoreFrameworkDependent=false`) and after.

## Leftover pass (supersedes the "Not done on purpose" list above where it differs). Still NOT built or measured: no .NET SDK in the authoring sandbox.
| Item | State |
|---|---|
| JSON source generation | **Done for every file Move It keeps on disk** (50 call sites, `src/Core/AppJson.cs`: `AppJson`, `AppJsonIndented`, `AppJsonCaseInsensitive`). **Not done on purpose:** the 8 remaining reflection calls and the 77 transfer frames use anonymous objects, which a source generator cannot describe. They stay on reflection. `MoveIt.dll` is never trimmed in `TrimMode=partial`, so those types survive. `-p:TrimExperiment=true` now also sets `JsonSerializerIsReflectionEnabledByDefault=true` (a trimmed app has reflection JSON OFF by default, and the frames would throw). |
| Trimming | Still opt-in only (`-p:TrimExperiment=true`). Turning it on by default needs the click-through on Windows with the numbers below. |
| Single file | Not possible for an unpackaged WinUI 3 / Windows App SDK app (native DLLs and XAML resources must sit next to the exe). Not changed. |
| Phone app on demand | **Done, opt-in by CI flag.** `-p:CompanionApkSha256=<hash> -p:CompanionApkUrl=<release asset>` removes `MoveIt-Companion.apk` from the package; `OnDemandBinaries.TryEnsureCompanionApkAsync` fetches it once when the Android screens open (SHA-256 checked, only `github.com/Aryangupta-builds/Move-it/releases/download/.../MoveIt-Companion.apk`). No file: the official QR page, as before. Without the two flags nothing changes. |
| ARM64 | App matching was already there (`DeviceCapabilities.Arch`, `MigrationPlan.ArchMismatch`, winget picks the installer for the OS CPU). New: the direct build can target ARM64 (`-r win-arm64 -p:Platform=ARM64`). The Store package stays x64 (a build error says so) until an ARM64 `MoveItMenu.dll` exists. |

### Turn the phone app on demand ON in CI (not done in the workflow: a release gate cannot be changed without a run)
In both publish steps, when `RELEASE_TAG` is set and `Companion/MoveIt-Companion.apk` exists, add
`-p:CompanionApkSha256=$((Get-FileHash Companion/MoveIt-Companion.apk -Algorithm SHA256).Hash) -p:CompanionApkUrl=https://github.com/Aryangupta-builds/Move-it/releases/download/$env:RELEASE_TAG/MoveIt-Companion.apk`
(also on the Visual Studio MSBuild fallback line), and change the Store check `publish-store/Companion/MoveIt-Companion.apk` into "the file OR the pin in MoveIt.dll". The release already attaches the same file as `MoveIt-Companion.apk`.

### Measure (needs Windows), then fill the table at the top
1. `-p:StoreSlim=false -p:StoreFrameworkDependent=false` = before. Normal Store build = after. Add `-p:CompanionApkSha256=... -p:CompanionApkUrl=...` for the third column.
2. `tools/measure.ps1` for cold start and idle memory. ReadyToRun on, but `Microsoft.Windows.SDK.NET.dll` excluded: keep it only if cold start is within 300 ms.
3. `-p:TrimExperiment=true`: run `--selftest` and every screen before it is ever made the default.
