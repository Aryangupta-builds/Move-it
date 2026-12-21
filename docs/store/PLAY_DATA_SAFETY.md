# Google Play: Data safety, permissions and submission notes

Applies to the **store** flavor (`bundleStoreRelease`, file `app-store-release.aab`). The sideloaded **full** APK is not on Google Play.
Source of truth for the wording: `website/privacy.html` (the only copy of the policy). If the app's behavior changes, change the policy first, then this file.
Nothing here contains a real identity: fill the placeholders only inside Play Console.

## Blocking items (cannot be solved in code alone)

| # | Item | Why | Who |
|---|---|---|---|
| 1 | **Target API level.** `targetSdk` is 34. Google Play requires **36** (Android 16) for new apps and updates since 2026-08-31. | The upload is rejected below that. Moving to 36 changes runtime behavior (edge-to-edge layout, back handling, foreground-service rules, the 16 KB page-size rule for native libraries such as `libcloudflared.so`), so it needs a build and a test on real devices; it was **not** changed blindly. CI prints a warning until it is done; then switch the CI step to `python3 tools/android_checks.py targetsdk --require`. | Owner decision + a device test |
| 2 | Google Play Console developer account, app created, **Play App Signing** enrolled | Needed to upload the `.aab`. Keep the release keystore (`MOVEIT_KEYSTORE_*` secrets) as the *upload key*. | Owner |
| 3 | Privacy policy URL live (`<PRIVACY_POLICY_URL>`) | Required by Play | Owner (site deploy) |
| 4 | Data safety form, content rating (IARC), target audience, ads declaration, app access, permission declarations (below) | Console forms | Owner, using this file |

## What the store build can do (and cannot)

No Play-restricted permission is in the store build: no all-files access, no SMS/MMS, no call log, no installed-app list, no package installer, no
battery-optimisation exemption. CI proves this on every build with `tools/android_checks.py manifests` (and `tools/test_android_checks.py`).
Contacts and calendar *migration*, whole-phone backup/restore, app installs and the text-message copy exist only in the full APK. The store build also does
not declare `WRITE_CONTACTS`, `READ_CALENDAR`, `WRITE_CALENDAR`, which only those features use. Where the full build shows a one-tap battery dialog, the store build
opens Android's plain battery settings list instead (`Distribution.batteryIntent`).

## Data safety form: suggested answers

Definitions follow Google's: *collected* = sent off the device to the developer or a third party; data that only stays on the device, or that the person
sends to their own other device, is not "collected".

| Question | Answer | Note |
|---|---|---|
| Does the app collect or share any of the required user data types? | **No data collected, no data shared** | The developer runs no server and receives nothing. There is no account, analytics, ads or crash upload |
| Is all of the user data encrypted in transit? | **Answer "No" unless you drop the plain-HTTP QR upload** | Phone-to-PC file *contents* are encrypted between latest versions, but file names and the pairing code travel unprotected on the local network and a phone-browser QR upload is plain HTTP (see policy). Play asks about data the app handles; answering "Yes" would be wrong. Only matters if the form requires it because you declared collection |
| Can people request that their data be deleted? | Not applicable (nothing is collected). Uninstalling removes everything the app stores | |
| Independent security review | **No.** Do not claim one; the policy says the encryption is not audited | |
| Families / children | Not designed for children. Target audience 18+ or 13+ (owner choice) | |

### Two optional features to decide on before submitting

The form is about *your* collection, but a reviewer may read the policy and see that these send traffic through third parties:

1. **Share with a link** on Android uses a `localhost.run` SSH tunnel; the provider carries the traffic and could technically see it. It is off until the person starts a share.
2. **Global Chat** goes to an address or relay the person sets up (Move It provides none). Off by default, time-boxed, allowlisted.

Default answer above treats both as person-initiated transfers, not developer collection. If you want the most conservative reading, declare "Files and docs" and
"Messages" as *shared* with a third party for *app functionality*, *optional*, *not collected by the developer*, and keep the policy text as it is. **This is a decision for the owner**; the app behavior is not changed either way.
Before release, also confirm whether the store build includes the link-share tunnel at all (`ShareLink.kt` is not gated by `Distribution.FULL`); if you would rather not have a third-party tunnel in the Play build, gate it the way the Windows Store edition gates cloudflared.

## Permission declarations (Play Console > App content)

Each permission left in the store manifest, why, and what Play asks.

| Permission | Why the store build needs it | Play form |
|---|---|---|
| `INTERNET`, `ACCESS_NETWORK_STATE`, `ACCESS_WIFI_STATE`, `CHANGE_WIFI_MULTICAST_STATE`, `CHANGE_WIFI_STATE`, `CHANGE_NETWORK_STATE`, `NEARBY_WIFI_DEVICES` (never for location), `ACCESS_FINE_LOCATION` (Android 12 and lower only, Wi-Fi discovery) | Find and talk to the other device on the local network; the optional local hotspot and Wi-Fi Direct join | None. Be ready to explain location on Android 12 and lower |
| `CAMERA` | Scan the pairing QR code. No picture is saved. `uses-feature camera` is optional | None |
| `READ_MEDIA_IMAGES`, `READ_MEDIA_VIDEO`, `READ_MEDIA_AUDIO`, `READ_MEDIA_VISUAL_USER_SELECTED`, `READ_EXTERNAL_STORAGE` (Android 12 and lower) | "Scan this phone": list photos, videos and audio so they can be sent to the PC | **Photo and video permissions declaration.** Play expects the system photo picker unless broad access is core. Moving a whole media library to a PC is the core function, so explain that; if the review says no, switch that screen to the photo picker and drop `READ_MEDIA_IMAGES`/`READ_MEDIA_VIDEO` |
| `READ_CONTACTS`, `GET_ACCOUNTS` | "Scan this phone" sends contacts to a PC as one `.vcf` file; account names are masked, no passwords | Disclose in the Data safety free text of the listing. Not a restricted permission |
| `WAKE_LOCK` | Keep Wi-Fi fast and the phone awake during a transfer | None |
| `POST_NOTIFICATIONS` | Transfer progress | None |
| `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_DATA_SYNC` | Transfers, backup and chat keep running with the screen off | **Foreground service types declaration** (Console > App content): type *Data sync*; explain "user-started file transfer between the person's own devices" |
| `FOREGROUND_SERVICE_SPECIAL_USE` | Share-with-a-link and chat run longer than the Android 15 six-hour limit of *data sync* | Same declaration: type *Special use*, with the plain-language reason, and a short screen recording of the user starting it |
| `WRITE_EXTERNAL_STORAGE` (Android 10 and lower only) | Save received files on old phones | None |

`android:usesCleartextTraffic="true"` is set because the transfer protocol and QR upload use HTTP on the local network. Mention it in the reviewer notes; it is
not used for the internet.

## Content rating and listing notes

- IARC: no violence, sexual content, gambling or purchases; no public user content. Users exchange files and messages only between devices they pair. Expected rating: Everyone.
- Category: Tools. Price: free. Contains ads: **No**. In-app purchases: **No**.
- Short and long description: reuse `STORE_LISTING.md` and replace the Windows-only parts. Do not list features the store build lacks (whole-phone migration, texts, call history, app install). Say honestly that the full version is on GitHub.
- Screenshots: take them from the store flavor with demo data only (synthetic names, no real photos or numbers).
- Release: upload `app-store-release.aab` from the tagged release run; `versionCode` is `10000 + run number` and only grows (CI checks the floor).

## Reviewer notes (paste into "App access" / release notes for review)

> Move It transfers files between the user's own devices on the same network. There is no account or sign-in, so no test login is needed. To try it, install on two
> devices, open "Send to a PC" or scan the pairing QR code shown by the Windows app. All optional internet features are off by default. The Google Play build does not read
> text messages, call history or the installed-app list and does not request all-files access.
