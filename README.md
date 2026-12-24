<p align="center"><img src="Assets/logo.png" width="120" alt="Move It logo"></p>
<h1 align="center">Move It</h1>
<p align="center">
<a href="https://github.com/Aryangupta-builds/Move-it/actions/workflows/build.yml"><img src="https://github.com/Aryangupta-builds/Move-it/actions/workflows/build.yml/badge.svg" alt="Windows build"></a>
<a href="https://github.com/Aryangupta-builds/Move-it/actions/workflows/android-companion.yml"><img src="https://github.com/Aryangupta-builds/Move-it/actions/workflows/android-companion.yml/badge.svg" alt="Android build"></a>
<a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue" alt="Apache-2.0"></a>
</p>

Move your files, photos and folders between Windows laptops and Android phones over your own Wi-Fi. No account, no cloud storage, no ads, no analytics.

Version 2.0.0 is still a **pre-release**.

## What you can do

| | |
|---|---|
| **Laptop to laptop** | Send chosen files, or use Complete migration: everything is ticked already, you check one summary and start. |
| **Phone and laptop** | Send photos, videos and folders either way. Phone to phone works with the Android app. |
| **Share with a link** | Let another device download from a link, on your network or (if you choose) over the internet. |
| **Local Chat (Beta)** | Private messages and files between paired devices. Global mode is optional and time-limited. |
| **Backup and sync** | Back up to an external drive, restore, and keep two folders in sync. |
| **Cleanup and tools** | Clean junk files, find big files, sort folders. The direct download can also update apps and drivers. |

Installed programs, passwords, sign-ins and keys are **not** copied. Move It brings your app list; the direct download can reinstall the apps that Windows' app installer (winget) knows.

## Screenshots

| Windows | Android tablet | Android phone |
|---|---|---|
| <img src="website/screens/home-light.webp" alt="Windows home screen"> | <img src="website/screens/tablet-light.webp" alt="Tablet home screen"> | <img src="website/screens/phone-light.webp" alt="Phone home screen"> |

<!-- Add these images, then remove the comment marks:
<img src="website/screens/transfer.webp" alt="Transfer some files">
<img src="website/screens/migration.webp" alt="Complete migration summary">
<img src="website/screens/chat.webp" alt="Local Chat">
-->

## Download

| For | Get it from |
|---|---|
| Windows 10 (version 1809) or newer, 64-bit | `MOVE-IT-Setup.exe` on [GitHub Releases](https://github.com/Aryangupta-builds/Move-it/releases) (full version) |
| Microsoft Store | Not published yet |
| Android 7.0 or newer | The APK on [GitHub Releases](https://github.com/Aryangupta-builds/Move-it/releases) only. It is not on Google Play. |

If the Releases page is empty, no release has been published yet; you can build from source below.

## Quick start

1. Install Move It on both devices and connect them to the same Wi-Fi.
2. On the old or sending device choose what to send. On the other one choose Receive.
3. Pick the device, type the pairing code, check the summary and start.

## Privacy and security

- Move It has no account, no analytics and no server of its own that stores your files.
- Transfers stay on your network unless you choose an internet option.
- These use the internet, and only when you turn them on or press the button: Global Chat (needs a way to reach the other device, such as a remembered address, a router port-forward or your own relay), Share with a link and Android Web Chat "Go global" (through a third-party tunnel), checking for updates, installing apps, and "Report a problem".
- "Report a problem" posts your text **publicly**. Nothing is sent until you press Send. Do not write names, passwords or phone numbers.
- An older Move It on the other laptop may not be able to encrypt. Move It warns you and asks before sending.
- Chat encryption has **not** been independently audited. A local share link is plain HTTP.

Full policy: [website/privacy.html](website/privacy.html).

## Microsoft Store edition

Because of Store rules it leaves out: driver installs, automatic app and driver updates, the "Popular apps" list, the winget-driven bulk elevation, and the in-app GitHub updater. It keeps the app updater and reinstalling the old laptop's apps (winget, after you agree), a read-only driver checker, and drive changes and hibernation (each after a preview and one Windows administrator question). The phone APK is not inside it. Updates come from the Store.
The firewall step shows a preview, then Windows asks for administrator permission once; it adds one rule for your local network only. Details: [docs/store/STORE_EDITION.md](docs/store/STORE_EDITION.md).

## Build from source

Windows app (needs Windows 10/11, the .NET 8 SDK and the Windows App SDK build tools):

```powershell
./tools/build.ps1                                   # direct build
python tools/store_manifest.py                      # Store edition: dry-run manifest (placeholder identity)
dotnet publish -c Release -r win-x64 -p:Platform=x64 -p:StoreBuild=true --self-contained true
```

Android app: open `android-companion/` with Gradle and the Android SDK (`assembleDebug`). It is one build with every migration feature; it is published only as an APK on GitHub Releases.

Tests and self-checks:

```bash
python -m unittest discover -s tools -p "test_*.py"   # release, version, pin and Store-manifest checks
node tools/relay/relay-selftest.js                    # relay
MoveIt.exe --selftest                                  # Windows app self-tests (and --smoketest)
gradle testDebugUnitTest                               # Android unit tests
```

## Repository layout

- `src/` Windows app (WinUI 3), one folder per feature
- `android-companion/` Android app (Kotlin)
- `installer/` Inno Setup script and the custom setup window
- `website/` web pages; `docs/` GitHub Pages redirect, the Store submission kit (`docs/store/`)
- `store/` Microsoft Store manifest template; `StoreAssets/` generated Store logos
- `tools/` build, signing and release scripts; `tools/relay/` the optional chat relay
- `Assets/`, `Companion/` icons and bundled binaries

## Signing and releases (maintainers)

A release is a `v*` tag. CI refuses to publish unless everything is set. Required, none of it is in the repository:

- Windows: secrets `SIGNING_CERT_PFX`, `SIGNING_CERT_PASSWORD`; `Updater.PinnedSignerSubject` in `src/Updates/Updates.cs` set to the certificate subject.
- cloudflared pinned (version and SHA-256, verified against the official release) in `tools/cloudflared.pin`.
- Android: secrets `MOVEIT_KEYSTORE_BASE64`, `MOVEIT_KEYSTORE_PASSWORD`, `MOVEIT_KEY_ALIAS`, `MOVEIT_KEY_PASSWORD`.
- Microsoft Store: repository variables `STORE_IDENTITY_NAME`, `STORE_PUBLISHER_DN`, `STORE_PUBLISHER_DISPLAY_NAME` from Partner Center ([checklist](docs/store/SUBMISSION_CHECKLIST.md)).
- `CHANGELOG.md` has a `## x.y.z` section; the versions in `MoveIt.csproj`, `installer/installer.iss` and the Android `versionName` equal the tag.

## Report a problem

In the app: Settings > About > Report a problem. Or open a [GitHub issue](https://github.com/Aryangupta-builds/Move-it/issues), or write to moveitwindows@gmail.com.
For a security problem do **not** open a public issue; follow [SECURITY.md](SECURITY.md).

## Contributing and license

See [CONTRIBUTING.md](CONTRIBUTING.md) and [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md). Licensed under Apache-2.0 ([LICENSE](LICENSE)); third-party notices in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
