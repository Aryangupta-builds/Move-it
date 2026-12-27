# Store certification audit (Phase 5)

Read from source only. No Windows build, self-test, smoke test, MSIX or WACK run was done for this audit.

## Findings and fixes

| Severity | Finding | Fix |
|---|---|---|
| High | Full migration ran `winget export --accept-source-agreements` in the Store edition without asking (`src/Transfer/Transfer.cs`, `ExportApps`) | Asks first (`Send_Click`); skipped if declined, `installed_apps.txt` is still sent |
| High | Four tiles / splash pictures over 204,800 bytes (WACK size limit) | Recompressed, same pixel sizes |
| Medium | Several winget start points relied only on their callers to have asked | All check `StoreEdition.MayRunWinget` |
| Low | Background upgrade and maker-app install had no edition check of their own | Guarded (`AutoUpdates`, `DriverInstall`) |
| Low | "Open in terminal" winget button put an unchecked package id on a `cmd` line | Id is validated first |

## Checked in source, no change

- Capabilities: only `internetClient`, `privateNetworkClientServer`, `runFullTrust`.
- `MoveItStartup` is `Enabled="false"`; "disabled by user / policy" is explained.
- Menu CLSID matches between manifest and `shellext/MoveItMenu.cpp`; the `.def` exports both COM entry points.
- Share target takes `StorageItems` only. All asset scales and target sizes exist with correct dimensions.
- APK is removed from the Store build (CI also checks).
- Self-update uses `StoreContext` only. The GitHub updater is compiled in but every Store path returns before it.
- Versions agree (2.0.0).

## Residual certification risks (owner decides)

| Risk | What to do if rejected |
|---|---|
| About page links to GitHub releases as the "full version" | Resolved: the link and the edition wording are removed (see docs/FEATURE_PARITY.md) |
| Driver install, bulk install and background app updates are now in the Store edition (parity work), together with maker-app installs through winget | If rejected, set the Store state of `DriverInstall` / `AutoUpdates` / `BulkElevation` to `NotSupported` and mirror it in the direct build, or discuss the exception process with Microsoft |
| The signed phone-app APK is inside the package | If rejected, add `<Content Remove="Companion\*.apk" />` back for `StoreBuild` and make `AndroidApp.Pick` use the official page |
| "Auto updater for apps" and app restore use winget (policy 10.2.3) | Set the Store state of `AppUpdater` / `WingetInstall` to `NotSupported` |
| "Share globally" uses a cloudflared quick tunnel | Set `GlobalLink` to `NotSupported`, or justify in the notes |
| Drive, hibernation, firewall changes raise a UAC prompt | Set the feature to `NotSupported` |
| Store QR code leads to an APK download page | Explain in the notes: nothing is bundled or installed by the PC app |

## Steps left for the maintainer

1. Partner Center account, reserve the name, set `STORE_IDENTITY_NAME`, `STORE_PUBLISHER_DN`, `STORE_PUBLISHER_DISPLAY_NAME`.
2. No signer subject is pinned yet (GitHub variable `SIGNER_SUBJECT`, or `Updater.SourceSignerSubject`): a release tag fails its signer check until it is set.
3. Run the CI `store` job; on a PC run `appcert.exe test -appxpackagepath <msix> -reportoutputpath wack-report.xml` and record it in `WACK_RESULTS.md`.
4. Fill `MSIX_VERIFICATION.md` on a real PC, including one launch with the internet off.
5. Publish the privacy policy, add screenshots, answer the age rating, paste the capability justifications.

If `tools/store/make_store_assets.py` is run again, the large pictures grow back; `tools/test_store_compliance.py` catches it.
