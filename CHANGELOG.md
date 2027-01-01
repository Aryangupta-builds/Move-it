# Changelog

All notable changes to Move It. The section for a version is used as the GitHub release notes
(a release tag fails in CI if its `## x.y.z` section is missing or empty).

## Unreleased: Folder Sync safety parity (Phase 7.4)

- Safety: every Folder Sync route now writes files by the same rules: local two-folder pairs, sync groups, laptop-to-laptop sync, conflict resolution, deletion recovery and interrupted copies. A file is written only where nothing exists, or swapped in by the verified atomic replace that keeps the old version in `.moveit-sync-trash` and undoes itself if the replaced file was not the one that was checked. There is no plain overwrite left.
- The receiver that answers the other laptop no longer has file logic of its own: it uses the same code as local sync (protected temporary file, verified replace, no-overwrite archive and trash, links refused). It refuses a write that does not say what it may replace, and a replaced or newly appeared file is reported per file instead of ending the connection.
- A laptop that runs an older Move It (no `safe` answer) is still read from, but nothing is sent to it. Update Move It on both laptops.
- Temporary and partial files are opened exclusively and checked on the open handle (links are opened as links, never followed), and their time is set through that handle. A link swapped in just before the final step is detected and undone.
- Archive names use the complete GUID. Note: the archive folder name is now 48 characters long, so very deep paths have less room under the Windows 260-character limit.
- Tests: source checks for all of the above, and a self-test block for the two-folder route. Not compiled or run on Windows or devices.

## Unreleased: integration fixes (upgrade phase 5)

- Windows: folders chosen with **Sync Selected Folders** are no longer lost when Move It is busy with a transfer or another page. They wait, and the setup page opens as soon as the app is free.
- Android: a permission refused anywhere in the app (QR scanner, notifications, hotspot) is now remembered, so Permission setup offers **Open settings** when Android will not ask again. Refusing the camera in the QR scanner offers Open settings or typing the code.
- No new permission, dependency or protocol change. Not compiled or run on devices.

## Unreleased: Android first-launch introduction and permission setup (upgrade phase 4)

- Android: a fresh install now opens a short introduction (Welcome, Easy device connection, Fast and private, Access) and a Ready to use page, then the app. It lists only connection methods the app really has (QR code, same Wi-Fi with a typed 6-digit code, phone hotspot, Wi-Fi Direct) and makes no encryption claim.
- The Access page offers two real permissions with an Allow button: **Notifications** (Android 13 and newer, for the transfer progress notification) and **Camera** (only to scan a QR code; typing the code still works). Each shows Allowed / Not allowed, a **Open settings** button once Android stops asking, and re-reads the real state when you come back from Settings. Continuing without allowing anything is fine.
- Files, the hotspot and Wi-Fi Direct are explained but never requested from this screen: Android's file picker is used for sending, and \"Nearby devices\" is asked when a hotspot or Wi-Fi Direct connection is started, as before.
- Existing users never see the introduction: an install that already has saved settings, or an app updated over an older version, is marked done silently. It is not repeated after updates. A share or pairing link that opens a fresh install is handled first; the introduction follows on the next launch.
- New **Settings > Background and permissions > Permission setup** reopens only the permission page (nothing is reset) and is found by Settings search. On a fresh install the battery question waits until the first transfer has finished.
- No new permission, dependency or Compose. Not compiled or run on a device.

## Unreleased: Folder Sync groups and Explorer "Sync Selected Folders" (upgrade phase 3)

- Windows: select two or more folders in File Explorer, right-click and choose **Sync Selected Folders** (Store edition: "Sync Selected Folders with MOVE IT", shown only for two or more folders; direct build: "Sync selected folders with MOVE IT"). Move It opens a setup page that lists every folder. Nothing is copied or deleted until you choose the direction (there is no default), read what will happen and confirm.
- New **Sync groups** (Settings > Sync, Utilities): keep three or more folders in step, or copy one source folder to several. Choices: two-way or one-way, subfolders, patterns to include or leave out, what to do with conflicts (ask, keep both, newest wins), what to do with deleted files (ask, or move to the sync trash), and when to sync (only on request, regularly, or by watching the folders while Move It runs).
- Safety: the first sync only copies and never deletes; a replaced or deleted file is moved to `.moveit-sync-trash`, never erased; a folder that cannot be reached or opened is never read as "everything was deleted"; a large batch of deletions always asks; conflicts are never guessed; unfinished copies leave no half-written file. The management page can sync now, pause, resume, stop (files stay as they are), resolve conflicts, review deletions, show recent activity and errors, and change options.
- A group's folders and direction can be changed later (it then starts over with a new, non-deleting first sync). Big files that were interrupted continue where they stopped, locked files are retried, and automatic sync offers to start Move It with Windows.
- The direct installer now also ships the right-click helper so "Sync selected folders with MOVE IT" appears only for two or more folders (plain verb as fallback). Closing the window keeps Move It in the tray while a group syncs by itself.
- The older two-folder pairs and the transfer engine are unchanged. Not compiled or run on devices yet.

## Unreleased: settings search (upgrade phase 2)

- Windows: Settings search also understands the words people type for a setting ("rename", "download", "autostart", "night"). When nothing is found it offers example searches you can tap.
- Android: Settings search ranks results by meaning instead of plain text matching: synonyms, plurals and one typo are understood, and each result shows its category and the number of results.
- Only settings that really exist on the screen are found. No change to the transfer engine, protocol, pairing or confirmation steps. Not compiled or run on devices when this entry was written.

## Unreleased: premium Sender and Receiver screens (upgrade phase 1)

- Windows: the file-selection page is now "Send Files": a drop area that lights up while you drag over it, a file list with a preview or type icon, name, type and size per row, the count and total size, remove / clear all, and one "Choose device" action. The device page shows what is being sent. The Receive pages have a "Receive Files" heading, a card with this device's name and address, and a clearer pairing-code card.
- Android: the Send screen has a hero card for choosing files or a folder, rounded file rows with thumbnails, count and total size and a "Choose device" action; the device page shows a "Sending N files" chip; the Receive screen shows this device's name and the pairing code in large type.
- Windows: the receive question is one centered Receive files? card (sender icon and name, file count and total size when known, one safety line, Deny / Allow) and, after Allow, an Allowed card with Cancel. A phone asking to connect gets the same single question instead of Connect this device?. Same security: nothing is saved or paired without the answer. Not compiled or run on devices.
- No change to the transfer engine, protocol, pairing or confirmation steps. Progress, speed, time left and the finished / cancelled / failed states are the existing ones. Not compiled or run on devices when this entry was written.

## Unreleased: safety check before sending

- New Settings switch "Safety check before sending" (Windows and Android, on by default). This is a small extra check for a few well-known risky patterns, not antivirus software. Files with a finding are not sent, not changed and not deleted; they are listed with the reason on the result screen and in the report. Turn it off for a faster move.
- Works for complete migration, file transfer, the send queue and Windows to phone, and for Android to laptop. It runs offline on the sending device. Extra hashes can be added in `blocklist.txt` (Windows: `%LOCALAPPDATA%\MoveIt\Security\`, Android: the app's files folder).

## Unreleased: TEMPORARY detailed transfer report + Android build fix

- TEMPORARY (remove after tuning, see docs/TEMP_TRANSFER_REPORT.md): every transfer writes a very detailed report to Documents\MoveIt-TEMP-Transfer-Diagnostics (speed per second, what limited it, every file, engine decisions, findings with estimated seconds saved) so the transfer speed can be analysed and improved.
- Android: removed the last references to the removed chat (ChatLock, ChatEngine, ChatMode, ChatFilePanel, ChatProfileUi, WebChatScreen, ClipInbox, chat.openLink) from MainActivity.kt. They no longer exist, so the Kotlin build stopped with "Unresolved reference".

## Unreleased: Storage manager, Apps & Updates, Folder Sync and More

- Storage manager no longer scans the C: drive by itself: you choose the drive first. The buttons under the numbers (Organize folder dashboard, Export report, Rescan, Another drive) stay in view and are no longer cut off.
- Apps & Updates: two columns for a 16:9 window. Outdated apps show their icons, Driver updates sit next to them, and Automatic updates is folded away until you open it.
- Folder Sync: two columns for a 16:9 window (how it works on the left, the folder choice and the button on the right).
- More: the four cards have a light glass tint and an edge on all four sides, and the block is centred in the window.
- Android: removed the last leftovers of the old store build (`Distribution.FULL`) that stopped the Kotlin build and the repository check.

## Unreleased: Liquid Glass menus

- Windows drop-downs, menus, flyouts and suggestion lists use acrylic glass with a light edge and rounder corners. High contrast is unchanged.

## Unreleased: docs cleanup (phase 6)

- README, security, contributing, release and Store documents no longer describe chat. Unused Windows chat notifications, page, setting and search word removed.

## Unreleased: chat removed from Android and website (phase 5)

- Removed Local Chat, Global Chat, Web Chat and clipboard sync from the Android app, and the chat relay tool. Old chat files already saved on a phone are not deleted by this change.
- Removed chat from the website and the privacy page.

## Unreleased: chat removed (phase 4)

- Removed Local Chat, Global Chat, Web Chat and paired clipboard sync from the Windows app. Saved chat files on the PC are not deleted.

## Unreleased: Smart Search (phase 1)

- Ctrl+K: grouped results (actions, settings, features, help, troubleshooting), English / Hinglish phrases, inline setting controls, page context, recent searches.
- One local knowledge base for help and known errors, shared with the Settings search. Results can only run approved actions.

## [2.0.0] - Unreleased

### Polish
- Integration (Phase 16): the release build of the Store edition now receives the release tag when it checks the bundled tunnel program, so an unpinned file stops the release. The Store listing draft, certification notes, README, privacy page and manifest comment now describe what the Store edition really does.
- Administrator steps (Phase 15): every step that asks Windows for administrator permission (hibernation, firewall rule, shrink / new drive, and in the direct build bulk install and driver changes) now starts through one checked door. Move It checks again that the person's edition allows the step, that the script matches that step and contains nothing that downloads, runs text as code, switches security off or changes services, tasks or accounts, and runs `powercfg` only from the Windows folder with its fixed command line. PowerShell is started by its full path, only one administrator step runs at a time, and a short local record (step, time, outcome; no paths) is kept in `%LOCALAPPDATA%\MoveIt\admin-actions.log`. The older driver installer no longer writes a script file into the temp folder. Screens and the Windows permission question are unchanged. Move It adds no separate administrator helper: it is not needed and would be a new way to gain administrator rights. Details and the options considered: `docs/store/PHASE15_ADMIN_COMPANION.md`
- Startup and updates (Phase 14): in the Store edition "Start with Windows" now really starts Move It in the tray when the tray is on (a Store startup task cannot pass the `--startup` argument, so Move It now recognises the Windows startup activation itself). When Windows refuses the setting, Move It says why (switched off in Settings, or by your organization) and can open Settings > Apps > Startup. "Check for updates" in About now asks the Microsoft Store about Move It's own update; "Update from Microsoft Store" installs it after you confirm. While Move It runs it asks the Store at most once a day and shows one notification per new version (follows the Notifications and Pause switches, never during a transfer). Move It downloads no installer in the Store edition. Details: `docs/store/PHASE14_STARTUP_UPDATES.md`
- Global link (Phase 13): Share globally now starts the bundled tunnel program only when it is exactly the file Move It was built with (SHA-256 from `tools/cloudflared.pin`, built into the app and checked again right before the start). A missing, unpinned or changed file is never started and every screen says which of these it is, instead of one fixed sentence. cloudflared's own API address can no longer be taken for the share link, and no tunnel token or certificate from the person's environment reaches the tunnel. Local sharing, the link rules (random token, expiry, password, only the chosen files) and the Full edition are unchanged. Details: `docs/store/PHASE13_GLOBAL_LINK.md`
- Backup (Phase 12): the drive backup no longer copies its own "MOVE IT Backup" folder when you choose a whole drive or a folder that holds earlier backups, and a full drive now stops the backup at once with one clear sentence instead of failing file after file. A backup that stopped is not marked complete, so running it again continues. Restore, Folder Sync and the Folder Organizer were reviewed and unchanged. Details: `docs/store/PHASE12_BACKUP.md`
- Store edition, Android app (Phase 11): "Don't have the app on your phone?" no longer ends in a dead end. Without an app file in the package it shows a QR code of the official download page and clear steps for Android's own install permission (Android 8+ and Android 7). The "No, I need the app" line no longer says "no internet needed" when that is not true. Move It still never installs anything on a phone. Details: `docs/store/PHASE11_ANDROID.md`
- Store edition, File Explorer (Phase 10): the right-click menu "Share with MOVE IT" now has four commands: Locally, Globally, Send to a device (laptop or phone), and Organize this folder (shown only when you pick one folder; it opens the Folder Organizer with that folder chosen, nothing is moved until you press Sort now). The Store package also registers Move It in the Windows Share button for files and folders, because a Store app cannot add a real "Send to" item. The direct installer gets the same "Organize this folder" entry. No registry writes, no new permissions. Details: `docs/store/PHASE10_EXPLORER.md`
- Store edition, firewall (Phase 9): new "Windows Firewall" tool. Move It reads Windows Firewall through Windows' own interface (no netsh) and recognises only its own rules. "Not working? Check why" tells apart: allowed, an old rule for an earlier copy of the app (after a Store update), switched off, blocked, no rule, firewall off. All three "Allow Move It in Windows Firewall" buttons now share one flow: a preview, then one Windows administrator question, then a read-back. The rule is narrow (inbound, this program, private network, local subnet only; public networks only if you tick it) and replaces earlier Move It rules, including ones open to every address. "Remove Move It's rules" removes only Move It's own. The Store edition no longer asks you to restart Move It as administrator for this. The Setup installer keeps its own rule.
- Store edition, hibernation (Phase 8): new "Hibernation" tool in both editions. It shows whether hibernation is on, the size of the hibernation file and whether Fast Startup is set, read without PowerShell or powercfg. "Turn on / Turn off hibernation" shows a preview, then Windows asks for administrator permission once; Move It says "done" only after it read the setting back. The Clean junk button uses the same code and now shows Windows' real answer. Fast Startup itself is not changed.
- Store edition, disk management (Phase 7): new "Disks and drives" tool (disks, volumes, partition style, SSD/HDD, bus, health) read without PowerShell; "Make a drive smaller" and "Make a new drive" with a size you choose, a preview, a backup box and one Windows administrator question. The migration "One new drive" option now works in the Store edition too. In both editions the administrator step no longer writes a script or result file into %TEMP%: the script goes in the command line and the answer returns through a named pipe. Hibernation stays out.
- Store edition, driver tools (Phase 6): "Auto updater for drivers" now opens in the Store edition as a read-only checker. It lists devices with driver version, date, provider, hardware id and Windows' own problem report (SetupAPI, no PowerShell), asks the Windows Update Agent directly for newer drivers, and opens the maker's official page or Windows Update (Optional updates). It never installs a driver or a maker app; the direct build is unchanged.
- App updater (5): winget's list is read by one parser and unreadable output is never called "no updates"; each row's versions are compared and unclear ones are marked and left out of background updates; "Updated" is said only after the installed version is read back; the history keeps the offered version and stays short; the Store-apps link is in both editions. See docs/APP_UPDATER.md.
- Bulk install (4.2): the Store edition refuses Popular apps installs in code, not just in the screen; Retry asks winget first and never reinstalls a listed app; one set of state words ("Finished, not confirmed" is not "Installed" and not "Failed"); one winget launch policy that refuses interactive mode; self-check and tests extended. See docs/BULK_INSTALL.md.
- Bulk install: the one administrator batch is sized to what fits in one command line; an install that winget cannot confirm is shown as "Finished, not confirmed" instead of installed; a package is never queued twice; Store edition app updater no longer opens a winget window per app.
- One-click bulk app install: tick many apps, confirm the list and terms once, one progress window and one summary with retry and log. No setup wizards where the installer supports silent mode, also in the Store edition. Setup edition: one Windows permission prompt for the list. New "Popular apps" list.
- Store edition: global link and firewall rule added. Driver tools and drive changes stay out. Installing the old laptop's apps and updating apps use winget after you agree; the "Popular apps" list is Setup edition only. cloudflared ships inside the package when pinned.
- Failures are explained in plain words, without codes. About shows the edition.
- Store edition: "Share with MOVE IT" (Locally / Globally) in the File Explorer right-click menu.
- Install and restore apps: Manual (tick) or Automatic (all). Store edition: a "Find in Store" button per app.
- Complete migration: everything ticked from the start, no questions about single files or empty folders.
- The send list clears after a finished transfer (laptop, phone, queue, Android). Unsent items stay; after a cancel or a lost connection the whole list stays.
- All dialogs and drop-down menus now share one rounded style that follows the app theme.
- Android is now ONE build, published only as the APK on GitHub Releases: the Google Play ("store") flavor, its app bundle, its manifest rules, the Play CI checks and the Play data-safety notes were removed. Every migration permission is in the one APK. `tools/android_checks.py` now checks the single merged manifest.
- Android Web Chat: "Going global" now shows what it is doing, a failure shows its plain reason with a "Try again now" button, and when the global link is ready the QR switches to it and the Wi-Fi link stays as a labelled second choice. The state logic has JVM tests. The Android CI now builds cloudflared into the APK as soon as it is pinned in tools/cloudflared.pin.
- Android: every dialog and sheet now has the same card look (same corner radius and colours, solid, no see-through glass); the last two plain system dialogs were moved to it.
- Settings > About: "Report a problem" is the one in-app box (theme-aware, privacy line always visible); the GitHub page button is now called "Open on GitHub".
- Go Global no longer asks for an address in the normal flow: when Move It knows no way to reach the device it says so in one sentence, and the address form is only behind Options...
- Settings > About has "Report a problem": a simple box, no GitHub account needed.
- Website: a place for the demo video.

### Security and trust
- Releases are Authenticode-signed and verified (`signtool verify /pa`) before any checksum is made; a release is never published unsigned.
- The in-app updater checks the SHA-256 and the Authenticode signature, and only installs a file signed by Move It's pinned publisher.
- cloudflared is pinned to one verified version and hash (`tools/cloudflared.pin`) instead of "latest".
- The Android release APK and app bundle are signed with the release key and verified in CI.

### Added
- Android Google Play build: no battery-optimisation exemption and no unused contacts/calendar-write permissions (it opens Android's battery settings instead); CI checks the merged manifests, the release APK signature (not the debug key) and the versionCode floor with tested rules (`tools/android_checks.py`).
- Google Play data-safety, permission and submission notes in `docs/store/PLAY_DATA_SAFETY.md`.
- Download page has a "Get it on Google Play" button that stays hidden until the listing is live.
- Android unit tests for the chat transport policy.
- CI checks that the app, installer and Android versions agree with the release tag.
- Microsoft Store edition (MSIX, `-p:StoreBuild=true`): same core features, without administrator actions, winget, driver tools, the internet share link and the in-app updater (the Store updates the app). Start with Windows uses a StartupTask.
- Documented feature matrix and submission kit in `docs/store/`.
