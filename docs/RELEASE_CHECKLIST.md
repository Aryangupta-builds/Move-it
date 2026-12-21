# Release checklist

## Status
- Automated (CI): builds, self-tests, smoke tests (direct and Store), release checks, signing and verification, MSIX, WACK on tags, Android release.
- Run while preparing this file (Linux): `tools` unit tests (45 passed), relay self-test (passed).
- Not run yet: Windows build, `--selftest`, `--smoketest`, Android Gradle tests, WACK, every manual test below.

## Needed before the first tag (people only)
- [ ] Secrets `SIGNING_CERT_PFX`, `SIGNING_CERT_PASSWORD`; `Updater.PinnedSignerSubject` set
- [ ] Secrets `MOVEIT_KEYSTORE_BASE64`, `MOVEIT_KEYSTORE_PASSWORD`, `MOVEIT_KEY_ALIAS`, `MOVEIT_KEY_PASSWORD`
- [ ] Variables `STORE_IDENTITY_NAME`, `STORE_PUBLISHER_DN`, `STORE_PUBLISHER_DISPLAY_NAME` (Partner Center)
- [ ] Play Console account; final product name confirmed
- [ ] "Report a problem": set up, or hide the button for this release

## Manual tests
- [ ] Direct install on a clean Windows 10 and 11 PC
- [ ] Upgrade over the previous version keeps settings and paired devices
- [ ] MSIX install, upgrade, uninstall
- [ ] Local Chat; Global Chat (off by default, expires on time)
- [ ] Transfer: PC to PC, phone to PC, PC to phone, phone to phone
- [ ] Migration and cleanup with test data only
- [ ] Update with a good signed installer is accepted; unsigned or altered one is refused
- [ ] Android install, then update over it

## Cut the release
1. Date the `## [2.0.0]` section in `CHANGELOG.md`; merge; wait for a green branch build.
2. `git tag v2.0.0 && git push origin v2.0.0`
3. Check the release assets and `.sha256` files; record WACK in `docs/store/WACK_RESULTS.md`.
4. Store: follow `docs/store/SUBMISSION_CHECKLIST.md`.
