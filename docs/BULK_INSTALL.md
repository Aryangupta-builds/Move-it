# One-click bulk app install

Entry points: "Install and restore apps" (the old laptop's apps and, in the Setup edition, "Popular apps") and the Android app match.

## Flow
1. Tick apps, press Install.
2. Check: winget 1.6 or newer, already installed, no installer for this laptop, terms link per app.
3. One consent screen: the list, the terms links, one "I accept" box.
4. One progress window. One app at a time. "Stop after this app" never kills a running installer.
5. One summary with the log and Retry. The log is also saved in the reports folder.

## Code
| File | Job |
|---|---|
| `src/Migration/BulkInstall.cs` | queue, duplicate removal, winget arguments, state words and counters, exit codes, verification, retry decision, elevated batch |
| `src/Migration/BulkInstallUi.cs` | edition gate, consent, progress, summary, retry |
| `src/Migration/BulkCatalog.cs` | the ONE catalog ("Popular apps") and its edition gate |
| `src/Migration/AppsRestore.cs` (`Winget`) | the one winget launch policy (`HiddenStart`) |
| `src/App/SelfTestBulk.cs` | checks of the pure rules (`MoveIt.exe --selftest`) |

## Which edition shows what
| | Setup edition | Microsoft Store edition |
|---|---|---|
| "Popular apps" list | shown | **not shown**, and `BulkCatalog.All` is empty there |
| Install from the Popular apps list | yes | **refused** by `BulkInstallFlow` (`BulkPlan.AllowedInEdition`), whichever screen asks |
| Install the old laptop's apps (its apps.json) | yes | yes, after the winget agreement. "Find in Store" rows are also offered |
| One administrator prompt for the list | yes (account in Administrators) | no: Move It never elevates itself |
| App updater (winget) | hidden, silent | hidden, silent (the same code). No window per app |

The gate is one function (`StoreEdition.CatalogShown`). Every screen reads the list through `BulkCatalog.All`, and the install flow checks every job again, so hiding a button is not the only protection.

Why: Microsoft Store policy 10.2.3 (read on Microsoft's current policy page) says a product must not offer to install secondary software that is not developed by the publisher and does not enhance the product. A list of other makers' apps fits that wording. The old laptop's apps are the thing the migration moves, so they stay; whether certification agrees is not known. Policy 10.2.4 asks to disclose a dependency on other software at the start of the Store description (winget / App Installer). Certification is not guaranteed. To show the list in the Store edition the product owner must change `CatalogShown` and accept the risk.

## Duplicates
A package is identified by its source and package id (case ignored), never by its display name. `BulkPlan.RemoveDuplicates` keeps the first one. The Popular apps list leaves out ids that are already in the old laptop's list. Two packages with similar names stay two packages.

## What a status means
| Shown | Meaning |
|---|---|
| Waiting / Retry pending | not started yet (Retry pending: you pressed Retry and it is not started yet) |
| Installing… | an installer is running |
| Installed | winget exited with success AND `winget list` then showed the app |
| Already installed | it was there before, or Retry found it listed |
| Installed, restart needed | winget said so; not re-checked |
| **Finished, not confirmed** | the installer exited with success but `winget list` (asked up to three times) did not show the app, or winget did not answer. NOT counted as installed, and it is not "Failed" |
| Needs you / Needs administrator | no installer for this laptop, an id that is gone, a refusal, or a permission problem |
| Failed | the installer reported an error, could not start, or took over 30 minutes |
| Cancelled / Skipped | you said no to Windows permission, or you stopped the list |

The counters in the progress window (installed, not confirmed, not installed, remaining) are computed from these states by `BulkPlan.Counts`.

## Retry
Retry first asks winget again. An app that is listed now is not installed a second time: it becomes Installed (if it was "Finished, not confirmed") or Already installed. Only the apps that are still not listed run again, in "progress" mode (the installer shows its progress and can raise a Windows prompt). Retry does not use silent mode.

## Silent installs: what is and is not promised
Move It passes winget's `--silent`. What "silent" means is in each package's manifest, and Move It never invents installer switches. An installer can ignore it and show its own window; Move It does not hide or kill such a window (the only stop is the 30-minute limit per app, which also ends an installer that waits for a person). Nothing in this repository proves that any catalog app installs without a window.

## The winget launch policy
Every install and update path starts winget through `Winget.HiddenStart`: no shell, arguments one by one, no console window, output read by Move It, and `--interactive` / `-i` refused with an exception in every edition. The Store updater no longer opens a winget window per app. The old "Open winget in a window" link after a failed update is not shown in the Store edition (it started cmd.exe); the Setup edition keeps it. Other winget calls (export of the app list, icon lookup, source check) only read.

## Administrator permission (Setup edition)
Move It starts one elevated PowerShell (one UAC prompt). Its list is fixed when it starts; over the pipe it accepts only "stop". It runs `winget.exe` from the admin-only App Installer folder. The batch holds as many apps as fit in one command line (never more than 120; long ids and versions make it fewer, `BulkEngine.FitBatch`), the rest run without it. Offered only to accounts in the Administrators group. Apps that refuse an administrator install (exit 0x8A150056, Spotify) run afterwards without it. Child installers of the elevated process inherit its rights, so they should not ask again: this is expected and has not been run.

## Store edition
Move It never elevates itself. Installers that need permission ask on their own; "Run as administrator" usually stops that.

## The catalog
Package ids are the ones in the repository before this work. None was changed or checked. "Validated" means somebody ran the id and its silent install on a real PC; it is "no" for every entry. A gone id is reported at install time ("Needs you"), never replaced by a guess.

| Package id | Name | Group | Refuses administrator install | Validated |
|---|---|---|---|---|
| `Google.Chrome` | Google Chrome | Browsers | no | no |
| `Mozilla.Firefox` | Mozilla Firefox | Browsers | no | no |
| `Brave.Brave` | Brave | Browsers | no | no |
| `Discord.Discord` | Discord | Chat and meetings | no | no |
| `Zoom.Zoom` | Zoom | Chat and meetings | no | no |
| `Telegram.TelegramDesktop` | Telegram | Chat and meetings | no | no |
| `VideoLAN.VLC` | VLC media player | Media | no | no |
| `Spotify.Spotify` | Spotify | Media | yes | no |
| `Audacity.Audacity` | Audacity | Media | no | no |
| `OBSProject.OBSStudio` | OBS Studio | Media | no | no |
| `TheDocumentFoundation.LibreOffice` | LibreOffice | Documents and pictures | no | no |
| `Adobe.Acrobat.Reader.64-bit` | Adobe Acrobat Reader | Documents and pictures | no | no |
| `GIMP.GIMP` | GIMP | Documents and pictures | no | no |
| `Notepad++.Notepad++` | Notepad++ | Documents and pictures | no | no |
| `7zip.7zip` | 7-Zip | Utilities | no | no |
| `voidtools.Everything` | Everything | Utilities | no | no |
| `ShareX.ShareX` | ShareX | Utilities | no | no |
| `Microsoft.PowerToys` | PowerToys | Utilities | no | no |
| `Microsoft.VisualStudioCode` | Visual Studio Code | Developer | no | no |
| `Git.Git` | Git | Developer | no | no |
| `Python.Python.3.12` | Python 3.12 | Developer | no | no |
| `OpenJS.NodeJS.LTS` | Node.js LTS | Developer | no | no |
| `Valve.Steam` | Steam | Games | no | no |

## Terms
Terms are accepted only for the ids shown on the consent screen, after the person ticked the box. The terms link is the package's license URL (English Windows only), else its manifest page in Microsoft's winget-pkgs repository.

## Self-check (`MoveIt.exe --selftest`) and Python tests
- `SelfTestBulk.cs` BulkCheck and BulkRulesCheck call the real pure functions with fixed inputs. They start nothing, install nothing, need no administrator rights and can be repeated. Behavioural: Store gate, duplicates, state words, counters, retry decision, launch settings, elevated batch size, id validation. They do not prove how Windows, winget or any installer behaves.
- `tools/test_bulk_install.py` reads the C# source as text (source-structure checks) and checks that this document lists exactly the catalog ids. It is not a compile.

## Not verified
No C# compiler and no Windows were available. Nothing here is compiled or run, including the self-check. Not checked anywhere: that each catalog id exists today, how each installer behaves in silent mode, the one-UAC batch, the Store updater change, Store certification.
