<p align="center"><img src="Assets/logo.png" width="120" alt="Move It logo"></p>
<h1 align="center">Move It</h1>
<p align="center">
<a href="https://github.com/Aryangupta-builds/Move-it/actions/workflows/build.yml"><img src="https://github.com/Aryangupta-builds/Move-it/actions/workflows/build.yml/badge.svg" alt="Windows build"></a>
<a href="https://github.com/Aryangupta-builds/Move-it/actions/workflows/android-companion.yml"><img src="https://github.com/Aryangupta-builds/Move-it/actions/workflows/android-companion.yml/badge.svg" alt="Android build"></a>
<a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue" alt="Apache-2.0"></a>
</p>

Move files, folders and settings between Windows PCs and Android phones, on your own network. No account, no cloud, no ads, no analytics.

- **PC to PC and phone to phone:** pick what to bring along (supported data), check it, move it.
- **Phone to PC and PC to phone:** send photos, videos and folders either way, or share a link on your own network.
- **Keep things tidy:** clean junk files, find big and duplicate files, back up to a drive, keep two folders in sync, schedule transfers.
- **Local Chat (Beta):** private messages and files between your paired devices.

## Screenshots

| Windows | Android tablet | Android phone |
|---|---|---|
| <img src="website/screens/home-light.webp" alt="Windows home screen"> | <img src="website/screens/tablet-light.webp" alt="Tablet home screen"> | <img src="website/screens/phone-light.webp" alt="Phone home screen"> |

## Install

| Edition | Where | What it has |
|---|---|---|
| Direct (signed installer) | [GitHub Releases](https://github.com/Aryangupta-builds/Move-it/releases) | Everything, including the driver and app updaters, the internet share link and the Explorer right-click menu |
| Microsoft Store | Planned, not published yet | Everything except the tools the Store does not allow (see [docs/store/STORE_EDITION.md](docs/store/STORE_EDITION.md)); the Store keeps it up to date |
| Android | Release assets (signed APK); Google Play build prepared (see `docs/store/PLAY_DATA_SAFETY.md`), not live yet | Phone side of Move It |

Releases are signed. The in-app updater only installs a file whose SHA-256 and Authenticode signature match Move It's pinned publisher.

## Privacy

Move It has no account, no analytics and no server of its own that stores your files. Transfers and Local Chat stay on your own network.
Two optional features use the internet, only when you turn them on: Global Chat (off by default, time-boxed, allowlisted, files off by default; through a router port-forward or a relay you run)
and Share with a link (a Cloudflare quick tunnel on Windows in the direct build only, a localhost.run tunnel on Android). Chat encryption has not been independently audited.
The full policy is [website/privacy.html](website/privacy.html), the only copy.

## Build from source

Windows app (needs Windows 10/11, the .NET 8 SDK and the Windows App SDK build tools):

```powershell
./tools/build.ps1                                   # direct build
python tools/store_manifest.py                      # Store edition: dry-run manifest (placeholder identity)
dotnet publish -c Release -r win-x64 -p:Platform=x64 -p:StoreBuild=true --self-contained true
```

Android app: open `android-companion/` with Gradle and the Android SDK (`assembleFullDebug`, `assembleStoreDebug`). The `store` flavor has no Google Play restricted permissions.

Tests and self-checks:

```bash
python -m unittest discover -s tools -p "test_*.py"   # release, version, pin and Store-manifest checks
node tools/relay/relay-selftest.js                    # relay
MoveIt.exe --selftest                                  # Windows app self-tests (and --smoketest)
gradle testFullDebugUnitTest testStoreDebugUnitTest    # Android unit tests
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

## Contributing, security, license

See [CONTRIBUTING.md](CONTRIBUTING.md), [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) and [SECURITY.md](SECURITY.md). Licensed under Apache-2.0 ([LICENSE](LICENSE)); third-party notices in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
