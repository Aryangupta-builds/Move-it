# Upgrade Phase 4: Android first-launch introduction and permission setup

Status: **written, not compiled, not run on a device** (no Kotlin compiler, Gradle or Android SDK in the build environment).
Checked only by source checks: `python -m unittest tools/test_android_onboarding.py`.

## Files
- `android-companion/.../Onboarding.kt` (new): `OnboardingGate` (first launch / existing user decision) and `OnboardingUi` (the screens).
- `MainActivity.kt`: six small hooks (gate at the start of `onCreate`, show at its end, `onResume`, permission result, back, `onDestroy`) and one Settings row.
- `SettingsSearch.kt`: one alias so "Permission setup" is found by words like camera, notification, allow.
- `AndroidManifest.xml`: **unchanged**. No permission was added; both requested ones were already declared.

## Permission audit (target SDK 34, min SDK 24)
| Permission | Used for | Requested by onboarding? |
|---|---|---|
| POST_NOTIFICATIONS (Android 13+) | foreground-transfer progress notification | Yes, on the Access page (button), once offered the old "ask once" prompt stays quiet |
| CAMERA | QR scanner (`startQrScan`, already asked when Scan is tapped) | Yes, optional button; scanning still asks by itself; the typed 6-digit code is the alternative |
| NEARBY_WIFI_DEVICES / ACCESS_FINE_LOCATION (<= 32) | hotspot start, Wi-Fi Direct | No. Explained only; asked when the feature starts (existing code) |
| READ_MEDIA_*, READ_EXTERNAL_STORAGE, contacts, calls, calendar, SMS, MANAGE_EXTERNAL_STORAGE | phone migration and backups only | No. Sending uses the system file picker; migration asks on its own screens |
| REQUEST_IGNORE_BATTERY_OPTIMIZATIONS | long transfers | No. Existing one-time prompt, now skipped during the first session |
| INTERNET, WAKE_LOCK, foreground-service types, Wi-Fi state | normal permissions, no prompt | n/a |

## Behaviour
- Pages: Welcome (animated device-to-device picture, still when "remove animations" is on), Easy device connection, Fast and private, Access, Ready to use. Skip jumps to Access, never past it. Back steps back; on the first page it leaves the app (the introduction is shown again next launch).
- Permission states per row: Allowed, Not yet allowed / Not allowed (button Allow / Try again), blocked (Android will no longer show the dialog: button Open settings), Not needed (Android 12 and older for notifications, no camera). State is read from the system on every resume; nothing is a fake switch.
- Continuing without any permission is allowed. The Ready page states what is on and what alternative applies.
- Persistence (`moveit` preferences): `onboarding_v` = 1 when finished, `ob_pending` while a fresh install is unfinished, `ob_asked_<permission>` to tell "never asked" from "blocked". Finishing is saved when the Ready page is reached.
- Existing users: saved settings exist, or `lastUpdateTime > firstInstallTime` (an update), so they are marked done silently and never see it. A later release that needs a new permission should explain it at the point of use, as the existing prompts do; the version number allows a future contextual page without repeating the welcome.
- A share (`SEND`) or `moveit://pair` launch of a fresh install is handled first; the introduction appears on the next normal launch.
- Tablets/rotation: the layer is centred at most 520 dp wide; `recreate()` keeps the current page.

## Limitations
- No runtime validation: animations, dialog timing and TalkBack behaviour are untested.

## Follow-up fixes
- The battery question on a fresh install now waits for the first finished transfer (`has_transferred`), instead of appearing on the second launch. Existing users are unchanged.
- The Access and Ready pages keep their scroll position when they refresh after a permission dialog or Settings.
- While the screen is open the app underneath is hidden from accessibility services and restored on close; the layer has a pane title for TalkBack.
