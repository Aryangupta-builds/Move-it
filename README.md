<div align="center">

<img src="Assets/logo.png" width="112" alt="Move It logo">

# Move It

**Move your files, apps and settings to a new PC or phone, over your own Wi-Fi.**

No account. No cloud storage. No ads. No analytics.

<p>
<a href="https://github.com/Aryangupta-builds/Move-it/releases"><b>Download for Windows</b></a>
&nbsp;·&nbsp;
<a href="https://github.com/Aryangupta-builds/Move-it/releases">Android app (APK)</a>
&nbsp;·&nbsp;
<a href="https://aryangupta-builds.github.io/Move-it/">Website</a>
</p>

<p>
<a href="https://github.com/Aryangupta-builds/Move-it/actions/workflows/build.yml"><img src="https://github.com/Aryangupta-builds/Move-it/actions/workflows/build.yml/badge.svg" alt="Windows build status"></a>
<a href="https://github.com/Aryangupta-builds/Move-it/actions/workflows/android-companion.yml"><img src="https://github.com/Aryangupta-builds/Move-it/actions/workflows/android-companion.yml/badge.svg" alt="Android build status"></a>
<a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue" alt="Apache-2.0 license"></a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="website/screens/home-dark.webp">
  <img src="website/screens/home-light.webp" width="820" alt="Move It home screen on Windows">
</picture>

</div>

> **Status:** version 2.0.0. The Microsoft Store edition is not published yet.

## What it does

Changing laptops, or getting photos off a phone, usually means a cloud account, a cable or a pile of USB sticks. Move It sends your files straight from one device to another on your own network, and walks you through the whole move: choose what to send, pick the other device, check one summary, start.

- Windows laptop to Windows laptop, Windows and Android in both directions, and phone to phone with the Android app.
- A complete migration where everything is already ticked and you only confirm.
- Backup, restore, folder sync and cleanup tools in the same app.

Installed programs, passwords, sign-ins and keys are **not** copied. Move It carries your app list, and the app can offer to reinstall the apps that Windows' app installer (winget) knows, after you agree.

## Screenshots

<div align="center">
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="website/screens/tablet-dark.webp">
  <img src="website/screens/tablet-light.webp" width="520" alt="Move It on an Android tablet">
</picture>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="website/screens/phone-dark.webp">
  <img src="website/screens/phone-light.webp" width="220" alt="Move It on an Android phone">
</picture>
</div>

<!-- Still to add: real screenshots of the transfer screen, the connection step, Storage Manager and the complete migration summary
     (suggested folder: website/screens/). They are not in the repository yet, so none is linked here. -->

## Features

**Send and receive**
- Send chosen files and folders between laptops, or between a laptop and a phone, in either direction.
- Complete migration with one summary before anything starts.
- Pairing code, device discovery on your network, a transfer queue, history and a report you can read afterwards.
- Share with a link: another device downloads from a link on your network or, only if you choose, over the internet.

**Backup and sync**
- Back up to an external drive and restore from it.
- Folder Sync keeps two folders the same.
- Scheduled transfers.

**Storage Manager**
- Scan a drive you choose for junk, big files, old files and duplicates, review the result, then clean up.
- Folder Organizer sorts a folder into categories, with a preview before anything moves.
- Disk information, and changes such as shrinking a volume or creating a new one behind a preview and a Windows administrator prompt.

**Apps and drivers**
- Installed-apps list, restore and batch install from your old laptop's list and from a Popular apps list, through winget and only after you agree.
- App updates you control, with optional automatic updates that stay off until you switch them on.
- Driver check with version information and official maker links; driver installs go through Windows Update behind an administrator prompt.

**Windows extras**
- Right-click menu in File Explorer: Share with MOVE IT, Send to a device, Organize this folder.
- Hibernation and Windows Firewall rule tools, each with a preview first.

## How it works

1. Install Move It on both devices and join the same Wi-Fi.
2. On the sending device choose what to send. On the other one choose Receive.
3. Pick the device, type the pairing code, check the summary and start.

For a phone, the Android app can connect by scanning a QR code shown on the laptop. A link share can also be opened from any browser.

## Download and install

| For | Get it from |
|---|---|
| Windows 10 (version 1809) or newer, 64-bit | `MOVE-IT-Setup.exe` on [GitHub Releases](https://github.com/Aryangupta-builds/Move-it/releases), a signed installer |
| Microsoft Store | Not published yet. It is planned as the same app and feature set; only the update channel differs ([details](docs/FEATURE_PARITY.md)) |
| Android 7.0 or newer | `MoveIt-Companion.apk` on [GitHub Releases](https://github.com/Aryangupta-builds/Move-it/releases). It is not on Google Play. |

A brand-new signed release may still show a short Windows SmartScreen notice. If the Releases page has no release yet, none has been published; you can [build from source](#build-from-source).

## Requirements

- **Windows:** Windows 10 version 1809 (build 17763) or newer, 64-bit.
- **Android:** Android 7.0 (API 24) or newer.
- **Network:** both devices on the same network for direct transfer. The internet is used only by the features listed under Privacy.

## Privacy and security

- No account, no analytics and no server of Move It that stores your files.
- Transfers stay on your network unless you pick an internet option.
- The internet is used only when you turn a feature on or press its button: Share with a link (through a third-party tunnel), update checks, installing apps, and Report a problem.
- Report a problem posts your text **publicly**, and only after you press Send. Do not write names, passwords or phone numbers.
- Laptop-to-laptop transfers use an encrypted channel (ECDH P-256, HKDF-SHA256, AES-256-GCM) with the 6-digit pairing code mixed into the key. Repeated wrong codes are refused for a while.
- Known limits: a 6-digit code is not a strong secret, a local link share is plain HTTP, and Move It has not been audited by a third party. Use it on a network you trust. An older Move It on the other laptop may not be able to encrypt; Move It warns you and asks before sending.

Full policy: [privacy page](website/privacy.html). Reporting a vulnerability: [SECURITY.md](SECURITY.md).

## Documentation

- [Feature parity: Setup and Store edition](docs/FEATURE_PARITY.md) and [Store edition notes](docs/store/STORE_EDITION.md)
- [Bulk app install](docs/BULK_INSTALL.md)
- [App updater](docs/APP_UPDATER.md)
- [Release checklist](docs/RELEASE_CHECKLIST.md) and [Store submission checklist](docs/store/SUBMISSION_CHECKLIST.md)
- [Third-party notices](THIRD_PARTY_NOTICES.md)

## Build from source

Windows app (Windows 10/11, the .NET 8 SDK and the Windows App SDK build tools):

```powershell
./tools/build.ps1                                   # direct build
python tools/store_manifest.py                      # Store edition: dry-run manifest (placeholder identity)
dotnet publish -c Release -r win-x64 -p:Platform=x64 -p:StoreBuild=true --self-contained true
```

Android app: open `android-companion/` with Gradle and the Android SDK (`assembleDebug`).

Checks:

```bash
python -m unittest discover -s tools -p "test_*.py"   # release, version, pin and Store-manifest checks
MoveIt.exe --selftest                                  # Windows app self-tests (and --smoketest)
gradle testDebugUnitTest                               # Android unit tests
```

<details>
<summary>Repository layout</summary>

- `src/` Windows app (WinUI 3), one folder per feature
- `android-companion/` Android app (Kotlin)
- `installer/` Inno Setup script and the custom setup window
- `website/` web pages; `docs/` GitHub Pages redirect and the Store submission kit (`docs/store/`)
- `store/` Microsoft Store manifest template; `shellext/` Explorer menu for the Store package
- `tools/` build, signing and release scripts
- `Assets/`, `Companion/` icons and bundled binaries

</details>

<details>
<summary>Signing and releases (maintainers)</summary>

A release is a `v*` tag. CI refuses to publish unless everything is set. None of this is in the repository:

- Windows: secrets `SIGNING_CERT_PFX`, `SIGNING_CERT_PASSWORD`; GitHub variable `SIGNER_SUBJECT` (Settings > Variables > Actions) set to the certificate subject, exactly as `Get-AuthenticodeSignature` prints it (or `Updater.SourceSignerSubject` in `src/Updates/Updates.cs`).
- cloudflared pinned (version and SHA-256, verified against the official release) in `tools/cloudflared.pin`.
- Android: secrets `MOVEIT_KEYSTORE_BASE64`, `MOVEIT_KEYSTORE_PASSWORD`, `MOVEIT_KEY_ALIAS`, `MOVEIT_KEY_PASSWORD`.
- Microsoft Store: repository variables `STORE_IDENTITY_NAME`, `STORE_PUBLISHER_DN`, `STORE_PUBLISHER_DISPLAY_NAME` from Partner Center ([checklist](docs/store/SUBMISSION_CHECKLIST.md)).
- The versions in `MoveIt.csproj`, `installer/installer.iss` and the Android `versionName` equal the tag.

</details>

## Support

- In the app: Settings > About > Report a problem.
- [Open a GitHub issue](https://github.com/Aryangupta-builds/Move-it/issues) for a bug or a feature idea (there are templates for both), or write to moveitwindows@gmail.com.
- For a security problem do **not** open a public issue; follow [SECURITY.md](SECURITY.md).

## Contributing

Bug reports, ideas and pull requests are welcome, from first-timers too. Small, focused pull requests are the easiest to review. Read [CONTRIBUTING.md](CONTRIBUTING.md) first, and please follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## License

Move It is licensed under the [Apache License 2.0](LICENSE). Third-party components and their licenses are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
