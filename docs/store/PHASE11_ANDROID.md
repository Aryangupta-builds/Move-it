# Phase 11: Android Companion in the Store edition

Status: implemented in source. Not compiled or run here (no Windows machine, no phone). Checks: `tools/test_store_features.py`, `MoveIt.exe --selftest`.

## What was already there

- Phone to laptop transfer, wireless (same Wi-Fi) and cable (USB tethering): `AndroidUi.cs`, `WebShare.cs`, `WiredStatus.cs`. Nothing about it depends on the edition, so it is unchanged and works in the Store edition.
- The phone app is a signed APK on GitHub Releases (CI checks it with `apksigner`); the website shows its version, size and SHA-256 (`apk.json`).
- Direct build: the APK sits next to `MoveIt.exe` and a one-time link serves it from the laptop (`ApkOneShot.cs`, `/moveit.apk`).
- Store edition: `MoveIt.csproj` removes the APK from the package. Before Phase 11, "Don't have the app on your phone?" ended in "not inside this copy", and "No, I need the app" said "no internet needed", which was not true there.

## Audit

| Wish | Decision |
|---|---|
| Detect an Android device | The phone is found by its own app over the network (broadcast and the pairing code), and a USB-tethering link is reported by `WiredStatus`. Reading a bare USB phone needs adb or MTP, which is not part of Move It. Not added. |
| Wireless and cable transfer | Unchanged |
| APK from an official source | Done: QR code of the official download page (`AndroidApp.PageUrl`), shown in both places |
| User-initiated install | Only that. The phone downloads and opens the file; Android asks its own question |
| Explain Android install permission | Done: `AndroidApp.InstallHelp` (Android 8+ per-app "install unknown apps"; Android 7 "Unknown sources") |
| No APK inside the MSIX | Unchanged (csproj removes it) |
| Silent install over USB (adb) | Not done on purpose: it would need a bundled adb, USB debugging on the phone and an unverified executable in the package |
| Phone not available | The screens already wait for the phone and say what is needed (same Wi-Fi, or cable + tethering) |

## What changed

- `src/Transfer/AndroidApp.cs`: where the app comes from (`LaptopFile` or `OfficialPage`), the texts, one pure `Pick(store, fileExists)`.
- `src/Transfer/PhoneFindApk.cs`: when the laptop has no app file, the button now shows the official page QR plus the install help instead of a dead end. No server starts.
- `src/Migration/AndroidUi.cs`: the "No, I need the app" line follows the real source, and the install help is the shared text.
- `src/App/StoreEdition.cs`: `StoreFeature.AndroidApp` (direct Full, Store Partial) with a plain `Explain`; `--selftest` checks the choice and that the page route never promises "no internet".

## Limits

- The Store edition cannot hand the app over without internet on the phone.
- The page QR points to the project's GitHub Pages site. If that site is moved, change `AndroidApp.PageUrl` once.
- The fingerprint check is left to the person (the page shows the SHA-256); Move It does not download the APK itself.
