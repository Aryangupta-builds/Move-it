"""Source checks for upgrade Phase 4 (Android first-launch introduction and permission setup).
They read the source only: nothing here compiles or runs the app. Run: python -m unittest tools/test_android_onboarding.py"""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent
KT = ROOT / "android-companion/app/src/main/kotlin/com/moveit/companion"


def read(p):
    return p.read_text(encoding="utf-8")


ONB = read(KT / "Onboarding.kt")
MAIN = read(KT / "MainActivity.kt")
MANIFEST = read(ROOT / "android-companion/app/src/main/AndroidManifest.xml")


class Onboarding(unittest.TestCase):
    def test_only_real_permissions_are_requested_from_the_setup_screen(self):
        asked = set(re.findall(r"Manifest\.permission\.([A-Z_]+)", ONB))
        self.assertEqual(asked, {"POST_NOTIFICATIONS", "CAMERA"})
        for name in asked:
            self.assertIn(f"android.permission.{name}", MANIFEST, f"{name} is not declared")

    def test_no_broad_storage_or_location_request(self):
        for bad in ("MANAGE_EXTERNAL_STORAGE", "ACCESS_FINE_LOCATION", "READ_MEDIA", "READ_EXTERNAL_STORAGE", "READ_CONTACTS", "READ_SMS"):
            self.assertNotIn(bad, ONB)

    def test_no_new_permission_and_no_compose(self):
        self.assertNotIn("androidx.compose", ONB)
        gradle = read(ROOT / "android-companion/app/build.gradle.kts")
        self.assertNotIn("compose", gradle.lower())

    def test_notifications_only_on_android_13_and_newer(self):
        self.assertIn("Build.VERSION.SDK_INT >= 33", ONB)

    def test_denial_states_are_handled(self):
        for s in ("St.GRANTED", "St.CAN_ASK", "St.BLOCKED", "St.UNAVAILABLE", "shouldShowRequestPermissionRationale",
                  "ACTION_APPLICATION_DETAILS_SETTINGS", "hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY)"):
            self.assertIn(s, ONB)

    def test_existing_users_are_not_shown_the_introduction(self):
        gate = ONB.split("object OnboardingGate", 1)[1].split("class OnboardingUi", 1)[0]
        self.assertIn("existingInstall", gate)
        self.assertIn("lastUpdateTime", gate)
        self.assertIn("putInt(DONE, VERSION)", gate)

    def test_wired_into_the_activity(self):
        self.assertIn("OnboardingGate.shouldShow(this)", MAIN)
        self.assertIn("OnboardingUi.showIntro(this)", MAIN)
        self.assertIn("OnboardingUi.onResume()", MAIN)
        self.assertIn("OnboardingUi.onResult(rq)", MAIN)
        self.assertIn("OnboardingUi.onBack()", MAIN)
        self.assertIn("OnboardingUi.onDestroy(this)", MAIN)
        self.assertIn("OnboardingUi.showPermissionSetup(this@MainActivity)", MAIN)
        # the gate must run before the first settings read that could write
        self.assertLess(MAIN.index("OnboardingGate.shouldShow(this)"), MAIN.index("installCrashReporter()\n        Theme.init"))

    def test_request_codes_do_not_collide(self):
        codes = re.findall(r"requestPermissions\([^)]*\),\s*(\d+)\)", MAIN)
        self.assertNotIn("41", codes)
        self.assertNotIn("42", codes)
        self.assertIn("REQ_NOTIF = 41", ONB)
        self.assertIn("REQ_CAMERA = 42", ONB)

    def test_no_unverified_claims(self):
        low = ONB.lower()
        for claim in ("end-to-end", "encrypted", "military", "100% secure", "ai-powered"):
            self.assertNotIn(claim, low)

    def test_connection_methods_exist_in_the_app(self):
        self.assertIn("startOwnHotspot", MAIN)          # hotspot
        self.assertIn("P2pDirect", (KT / "P2pDirect.kt").read_text(encoding="utf-8"))   # Wi-Fi Direct
        self.assertIn("scanQr", MAIN)                   # QR
        self.assertIn("6-digit", MAIN)                  # typed pairing code

    def test_limitations_fixed(self):
        self.assertIn("batteryAskAllowed(this)", MAIN)
        self.assertIn("has_transferred", ONB)
        self.assertIn("IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS", ONB)
        self.assertIn("scrollTo(0, y)", ONB)

    def test_settings_entry_is_searchable(self):
        self.assertIn('"Permission setup"', MAIN)
        self.assertIn('"Permission setup" to', read(KT / "SettingsSearch.kt"))


if __name__ == "__main__":
    unittest.main()
