# App updater (Phase 5)

"Auto updater for apps" lists the apps that winget says have a newer version and updates the ones the person ticks. The logic without screen code is in `src/Updates/AppUpdateScan.cs`; the screen and the runner are in `src/Updates/AppUpdatesUi.cs`.

## What it does
1. **Discovery.** `winget upgrade --source winget` is read. winget decides what has an update; Move It does not invent updates.
2. **Reading the table.** One parser (`AppUpdateScan.Parse`). A row whose package id is cut off ("…") is counted and reported ("N line(s) could not be read"), not lost silently. Duplicates are removed by package id.
3. **Version check.** `AppVersion.Compare` compares the installed and the offered number. Only "offered is higher" is a **clear** update. "Unknown", "< 1.2", the same numbers with different text ("1.0-beta"), or no number at all are **unclear**: the row is still shown (winget listed it) with "(version check unclear)", and nothing says it is outdated.
4. **Unreadable is not "no updates".** "No updates found" is shown only for winget's own English "nothing to update" sentences or a table with no rows. Any other output (an empty answer, another Windows language) shows "The update list could not be read".
5. **Update.** The person ticks apps and presses Update. winget runs hidden and silent (the same launch policy as bulk install, no window per app, `--interactive` refused). Windows may ask for permission for an installer.
6. **Check afterwards.** When winget exits with success, Move It reads the installed version back (`winget list --id X --exact`). "Updated" is said only when the installed version is at least the offered one. If it is still the old one the row fails with an explanation. If the version cannot be read it says "Finished, but Move It could not confirm the new version", which is not "Updated". (Not done for maker apps from the driver page, which have no offered version, and for installs.)
7. **History.** `app-update-history.txt` in the reports folder: time, package id, the version offered, the result. It keeps the newest 1000 lines.

## Editions
| | Setup edition | Microsoft Store edition |
|---|---|---|
| Scan and update with winget | yes | yes, after the winget agreement; same hidden code path, never a window per app |
| Updates in the background by themselves | yes (settings) | no (`AutoUpdates` is not supported there) |
| What background updates may touch | only clear updates (new number higher); unclear ones are left for the person | not applicable |
| Apps installed from the Microsoft Store | not in winget's list; "Microsoft Store app updates" link | the same link: the Store updates them |

Updates of Move It itself are never done here: the Setup edition has its own signed updater, the Store edition is updated by the Store.

## Not covered, on purpose
- Apps winget cannot read a version for (winget counts them: "N package(s) have version numbers that cannot be determined"): Move It shows that count and does not say they are outdated.
- Apps that are not in winget's community source, apps that update themselves, portable apps winget does not track.
- Vendor sites are not searched. Move It never downloads an installer by itself: winget does, from its source, with its hash check.

## What the self-check and tests cover
`MoveIt.exe --selftest` ("App updater: ..." in `SelfTestUpdater.cs`) calls the real functions with fixed text and numbers: compare cases, a built table (rows, a cut-off id, duplicate ids, the unknown-version hint), the English "no update" sentence, unreadable output, reading an installed version, the update check, history trimming. It starts nothing. The tables in it are built to look like winget's output; no real winget output was used.
`tools/test_app_updater.py` reads the C# as text (source structure): one parser, no "no updates" guess from the text length, background updates limited to clear updates, the update check on the path, the Store link in both editions.

## Not verified
No C# compiler and no Windows were available. Nothing here is compiled or run. Not checked: winget's real table layout on a real PC (the parser reads columns by position and its hint lines in English, so another Windows language may give "could not read"), how long winget's list lags after an update (the check reads the list once), any real update.
