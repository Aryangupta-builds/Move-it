# Store submission checklist

## Human-only prerequisites (nobody can do these for you)
- [ ] Microsoft Partner Center developer account (individual or company)
- [ ] Reserve the app name in Partner Center (the owner confirmed the name is "Move It"; the Store may say it is taken: then stop and ask)
- [ ] Copy the three identity values from Partner Center > Product identity, and set them as GitHub repository VARIABLES (not secrets, they are public in the package):
      `STORE_IDENTITY_NAME`, `STORE_PUBLISHER_DN`, `STORE_PUBLISHER_DISPLAY_NAME`
- [ ] Windows code-signing certificate for the direct installer: GitHub secrets `SIGNING_CERT_PFX`, `SIGNING_CERT_PASSWORD`, and set `Updater.PinnedSignerSubject` to its subject
- [ ] Pin cloudflared (both editions; without it "Share globally" never starts and a release tag fails) in `tools/cloudflared.pin` (verify the hash against the official release page first)

## Before every submission
- [ ] `docs/store/STORE_LISTING.md` placeholders filled in Partner Center (URLs, e-mail); privacy policy is live at the URL you give
- [ ] Real screenshots (1366x768, 1920x1080, demo data) added to `docs/store/screenshots/`
- [ ] CI is green for a release tag: direct build, Store edition (self-tests, smoke test, MSIX), WACK `PASS`, Android signed APK
- [ ] `docs/store/MSIX_VERIFICATION.md` filled in from a real PC; `docs/store/WACK_RESULTS.md` updated
- [ ] Version in `MoveIt.csproj`, `installer.iss`, Android `versionName`, `CHANGELOG.md` and the tag all agree (CI checks)
- [ ] IARC age rating questionnaire answered as in the listing notes
- [ ] Notes for certification pasted (capabilities explained)

## Android
Move It for Android is published only as a signed APK on GitHub Releases (not on Google Play). The release run uploads `MoveIt-Companion.apk`; attach it to the GitHub release.
- [ ] The release APK is attached to the GitHub release and `apksigner` passed in CI

## Steps
1. Set the three `STORE_*` variables. 2. Tag the release (`git tag vX.Y.Z && git push origin vX.Y.Z`). 3. Download the artifact `MoveIt-Store-Edition` from the run.
4. Partner Center > New submission > Packages: upload the `.msix` (Partner Center signs it for the Store). 5. Fill Properties, Age ratings, Store listing from `STORE_LISTING.md`.
6. Submit for certification. 7. After approval, the Store delivers updates; the direct build keeps using the signed GitHub release.
