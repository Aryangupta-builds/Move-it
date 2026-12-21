# Changelog

All notable changes to Move It. The section for a version is used as the GitHub release notes
(a release tag fails in CI if its `## x.y.z` section is missing or empty).

## [2.0.0] - Unreleased

### Polish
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
