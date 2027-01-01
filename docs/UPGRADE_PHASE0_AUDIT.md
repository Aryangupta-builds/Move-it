# Move It upgrade: Phase 0 audit and implementation plan

This document records what the repository looked like before the upgrade started (audit of the uploaded `Move-it-main` tree)
and the plan for the six phases. All phases 0 to 6 are done (written and reviewed, not compiled).

## 1. What was audited

### Windows app
- WinUI 3 desktop app, `net8.0-windows10.0.19041.0`, Windows App SDK `1.6.250108002`, QRCoder 1.6.0 (`MoveIt.csproj`), platforms x64 and ARM64 (ARM64 for the direct build only).
- Two editions from one tree: the direct/GitHub build (`WindowsPackageType=None`, self-contained, Setup installer) and the Microsoft Store build
  (`STORE_BUILD`, MSIX, `store/Package.appxmanifest.template`, x64 only because `shellext/MoveItMenu.dll` is x64). Per-feature differences live in one table: `src/App/StoreEdition.cs`.
- One big `MainWindow` split into partial classes by folder (`src/Transfer`, `src/LinkShare`, `src/Network`, `src/Sync`, ...). Pages are built mostly **in code** (`Grid` + helpers `ATb`, `ABtn`, `ATile`, `ShareCard`, `WrapRow`, `FitLayout.TwoColumns`), a few are XAML (`MainWindow.xaml`: `RxPage`, `SendPage`, history, settings).
  Styles (`MiTitle`, `MiBody`, `MiCaption`, `GlassCard`, `MiButton`, `MiPrimaryButton`, tile brushes) come from `src/App/App.xaml`.
- No MVVM framework, no new dependencies are needed for UI work.

### Windows Sender / Receiver (the screens Phase 1 touches)
- `src/Transfer/SendReceiveFlow.cs`: `SendIntentPage` (Complete Data Migration | Transfer Some Files), `SendPickPage` (file selection, drag and drop, Ctrl+V, add files / folder), `RxRadarPage` (receive radar and other ways to receive).
- `src/Transfer/NearbyUi.cs`: device selection after file selection (`NearbyPage`, radar + other ways: code/IP, phone address, cable, QR same Wi-Fi, QR any network).
- `src/App/MainWindow.xaml`: `RxPage` (waiting view with pairing code / QR / link, live view with particle effect, progress, speed, ETA, file, format, size, files, cancel, result buttons) and `SendPage`.
- `src/LinkShare/ShareLinkUi.cs`: `ShareFileRow`, `ShareMeasure`, `ShareRefreshInfo` (file size / count measuring, thumbnails), reused by the Share-with-link pages.
- Transfer engine and protocol: `src/Transfer/Transfer.cs`, `ParallelChunks.cs`, `Adaptive.cs`, `Core/` (SessionManager, TransferSession, DiscoverySources). **Not touched.** `Prog(Done, Total, Speed, File, Index, Count, ...)` is the only progress source.
- Security and confirmation: pairing code, `PairPrompt.cs` (Allow/Deny), `AskReceiveAsync` (receiver accepts a batch), MalwareGate. **Not touched.**

### Android app (`android-companion`)
- Kotlin, plain Android Views built **programmatically** (no layout XML files, no Jetpack Compose, no AndroidX UI libraries), `compileSdk 34`, `targetSdk 34`, `minSdk 24`, one Activity (`MainActivity.kt`, `singleTask`) that swaps pages with `showPage(title, back, ...)`.
- Dependencies: zxing-android-embedded 4.3.0 and JSch 0.2.20 only.
- Send file selection: `SendSelect.kt` (`SendSelection`, `SendSelectUi`, uses the system file / folder pickers). Device choice: `SendDiscover.kt` (`SendDiscoverUi`, radar). Receive: `P2pScreen.showReceive`, progress card with state chip, big percent, speed / time left / files tiles, current-file row (`progressCard`, `progress`). Multi-device rows: `TransferRows.kt`.
- Foreground services: `TransferService` (dataSync), `BackupService`, `ShareService` (dataSync | specialUse). Back navigation: every page is opened with an explicit `back` lambda.
- Theme tokens: `Theme.kt` (same palette as the Windows app). Helpers: `label`, `lp`, `section`, `primaryButton`, `ghostButton`, `winBigCard`, `tileIcon`, `popIn`, `fmtBytes`, `dp`, `showSheet`.
- Permissions (AndroidManifest.xml) include INTERNET, CAMERA (asked when the QR scanner opens), POST_NOTIFICATIONS, NEARBY_WIFI_DEVICES (`neverForLocation`), READ_MEDIA_*, MANAGE_EXTERNAL_STORAGE (migration), contacts / calls / calendar / SMS (migration only), foreground-service types. No first-launch / welcome / onboarding code exists yet (grep found none) — relevant for Phase 4.

### Other areas (needed by later phases, audited now)
- **Settings search, Windows:** `src/Search/SearchEngine.cs` (47 lines, ranks `SearchDoc`s), `SearchKnowledge.cs`, `src/App/SettingsNav.cs` (376 lines), `CommandPalette.cs` (Ctrl+K). **Android:** an inline `field(s, "Search settings", ...)` in `MainActivity.showSettings` (line ~1338). Phase 2 extends these; it must build the catalog from the real settings only.
- **Explorer integration:** direct build = installer registry entries and a Send to shortcut; Store build = `windows.fileExplorerContextMenus` + `shellext/MoveItMenu.cpp` and a Share target. Route table: `src/App/ExplorerIntegration.cs`; entry points in `src/App/ShellShare.cs`. Existing actions: Share (locally / globally), Send to a device, Organize this folder. There is **no** multi-folder "Sync Selected Folders" action yet.
- **Folder Sync today:** `src/Sync/FolderSync.cs` (planner + apply for two reachable folders, deletions never run unless approved and go to `.moveit-sync-trash`), `SyncSide.cs`, `SyncDash.cs`, `SyncUi.cs`, `SyncNetUi.cs`, `FolderSyncPage.cs`. Phase 3 should build on this engine, not replace it.
- **Static checks available without a build machine:** `tools/test_*.py`, `tools/release_checks.py`, `tools/android_checks.py` (python). No .NET SDK, Kotlin compiler or Gradle is available in the environment used for this delivery.

## 2. Implementation plan

| Phase | Work | Status in this delivery |
|---|---|---|
| 0 | Audit and plan (this file) | **Done** |
| 1 | Premium Sender / Receiver UI (incl. Windows Receiver popup), Windows and Android, no engine or protocol change | **Done (written, not compiled)** |
| 2 | Settings search catalog and UI (Windows and Android) | **Done (written, not compiled)**, see `docs/UPGRADE_PHASE2_SETTINGS_SEARCH.md` |
| 3 | Explorer multi-folder "Sync Selected Folders" + sync setup, management and engine extensions | **Done (written, not compiled)**, see `docs/UPGRADE_PHASE3_FOLDER_SYNC.md` |
| 4 | Android first-launch intro and permission onboarding | **Done (written, not compiled)**, see `docs/UPGRADE_PHASE4_ANDROID_ONBOARDING.md` |
| 5 | Cross-platform integration | **Done (written, not compiled)**, see `docs/UPGRADE_PHASE5_INTEGRATION.md` |
| 6 | Final review and delivery summary | **Done**, see `docs/UPGRADE_PHASE6_REVIEW.md` (nothing compiled) |

### Phase 1 design decisions
1. **Windows Sender** (`SendPickPage`): new `src/Transfer/SendFilesUi.cs` replaces `RenderSendPick`. A "Send Files" heading, a drop zone that highlights while a drag is over it and shrinks to a slim strip once files are chosen, a file card with a type icon or real thumbnail, name, type and size per row, a count and total size line, remove per row and "Clear all", and one "Choose device" action. Drag/drop, Ctrl+V, folder counting and the engine hand-off (`OpenNearby`) are the existing ones.
2. **Windows device selection** (`NearbyPage`): heading, a chip that shows the selection being sent (count and size) and clear status text. All existing connection methods stay.
3. **Windows Receiver** (`RxRadarPage`, `RxPage` waiting view): "Receive Files" heading, a device identity card (name and address as other devices see it), refined pairing-code and QR cards, numbered instructions and a status line. Every named XAML element used by code-behind keeps its name. Accept / reject, pairing prompt and the live progress panel (percent, speed, ETA, file, format, size, files, cancel, completed / cancelled / failed result) are the existing ones.
4. **Android Sender** (`SendSelectUi`): hero drop card for the empty state, premium rows with thumbnail or type tile, count and total size, a bottom "Choose device" action. `SendDiscoverUi` gets a selection summary chip. **Android Receiver** (`P2pScreen.showReceive`): device identity card with a large pairing code. The existing progress card already shows state, percent, speed, time left, files, current file and completion states from real `P2pProgress` values and is kept.
5. **Windows Receiver popup** (`src/Network/PairPrompt.cs`, `src/Transfer/WebReceiveUi.cs`): the old full-window popup (logo, title, text, Deny / Allow) is now one centered glass card, `ReceivePrompt`: sender icon and name, Files and Total size boxes (only when known), one safety line, the optional Don't-ask-again box, Deny / Allow. After Allow the same card shows Allowed with a spinner and Cancel (`HoldAfterAllow`). The flow has ONE question: Receive files?. The separate Connect this device? wording is gone; a phone that asks for the pairing code gets the same Receive files? card (no count or size yet, because it has not chosen files). The question itself is kept on purpose: `WebShare` hands the pairing code over only after it is answered, and it also records the sender as allowed, so removing it would give the code to any device on the Wi-Fi. No protocol change.
6. No new dependencies, no Compose, no protocol, security or service changes. No numbers are invented: every value shown comes from existing measurements.

## 3. Honest status
Nothing in this tree was compiled or run (no .NET SDK, Kotlin compiler or Gradle in the build environment). Code was written against the APIs already used elsewhere in the repository and checked with the repository's python checks only.
