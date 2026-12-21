import unittest, android_checks as ac

def manifest(perms=(), comps=()):
    p = "".join(f'<uses-permission android:name="android.permission.{x}" />' for x in perms)
    c = "".join(f'<receiver android:name=".{x}" />' for x in comps)
    return f"<manifest>{p}<application>{c}</application></manifest>"

class Manifests(unittest.TestCase):
    def test_clean_store(self):
        self.assertEqual(ac.check_store_manifest(manifest(["INTERNET", "CAMERA"], [])), [])
    def test_store_with_sms_fails(self):
        self.assertTrue(ac.check_store_manifest(manifest(["READ_SMS"])))
    def test_store_with_battery_exemption_fails(self):
        self.assertTrue(ac.check_store_manifest(manifest(["REQUEST_IGNORE_BATTERY_OPTIMIZATIONS"])))
    def test_store_with_component_fails(self):
        self.assertTrue(ac.check_store_manifest(manifest([], ["SmsDeliverReceiver"])))
    def test_store_with_unused_calendar_fails(self):
        self.assertTrue(ac.check_store_manifest(manifest(["READ_CALENDAR"])))
    def test_store_keeps_contacts_for_phone_to_pc(self):
        self.assertEqual(ac.check_store_manifest(manifest(["READ_CONTACTS", "GET_ACCOUNTS"])), [])
    def test_full_complete(self):
        self.assertEqual(ac.check_full_manifest(manifest(ac.RESTRICTED_PERMISSIONS + ac.STORE_UNUSED_PERMISSIONS)), [])
    def test_full_missing_one(self):
        perms = [p for p in ac.RESTRICTED_PERMISSIONS + ac.STORE_UNUSED_PERMISSIONS if p != "READ_CALL_LOG"]
        self.assertEqual(len(ac.check_full_manifest(manifest(perms))), 1)
    def test_prefix_is_not_a_match(self):
        # READ_SMS_EXTRA must not count as READ_SMS
        self.assertFalse(ac._perm_present(manifest(["READ_SMS_EXTRA"]), "READ_SMS"))

GOOD = "Verifies\nSigner #1 certificate DN: CN=Example Release, O=Example\nSigner #1 certificate SHA-256 digest: " + "ab" * 32
class ApkSigner(unittest.TestCase):
    def test_good(self): self.assertEqual(ac.check_apksigner_output(GOOD), [])
    def test_debug_key(self):
        self.assertTrue(ac.check_apksigner_output(GOOD.replace("CN=Example Release", "CN=Android Debug")))
    def test_does_not_verify(self):
        self.assertTrue(ac.check_apksigner_output("DOES NOT VERIFY\nERROR: JAR_SIG_NO_SIGNATURES"))
    def test_no_certs(self): self.assertTrue(ac.check_apksigner_output("Verifies\n"))
    def test_empty(self): self.assertTrue(ac.check_apksigner_output(""))

class VersionCode(unittest.TestCase):
    def test_ok(self): self.assertEqual(ac.check_version_code('versionCode = 10_000 + (System.getenv("GITHUB_RUN_NUMBER")?.toIntOrNull() ?: 1)'), [])
    def test_lowered(self): self.assertTrue(ac.check_version_code('versionCode = 5_000 + (x ?: 1)'))
    def test_fixed_number(self): self.assertTrue(ac.check_version_code('versionCode = 12'))

class TargetSdk(unittest.TestCase):
    def test_old(self): self.assertTrue(ac.check_target_sdk("targetSdk = 34"))
    def test_current(self): self.assertEqual(ac.check_target_sdk("targetSdk = 36"), [])
    def test_missing(self): self.assertTrue(ac.check_target_sdk("nothing"))

class RepoState(unittest.TestCase):
    """the real files in this repository"""
    def test_real_gradle_versioncode(self):
        self.assertEqual(ac.check_version_code((ac.ROOT / ac.GRADLE).read_text(encoding="utf-8")), [])
    def test_real_store_manifest_removes_everything_restricted(self):
        text = (ac.ROOT / "android-companion/app/src/store/AndroidManifest.xml").read_text(encoding="utf-8")
        for p in ac.RESTRICTED_PERMISSIONS + ac.STORE_UNUSED_PERMISSIONS:
            self.assertIn(f'android.permission.{p}" tools:node="remove"', text, p)
        for c in ac.RESTRICTED_COMPONENTS:
            self.assertIn(f'.{c}" tools:node="remove"', text, c)
    def test_website_play_link_is_empty_or_the_real_listing(self):
        import re
        js = (ac.ROOT / "website/site.js").read_text(encoding="utf-8")
        m = re.search(r"var PLAY_URL='([^']*)'", js)
        self.assertIsNotNone(m, "PLAY_URL not found in website/site.js")
        self.assertTrue(m.group(1) == "" or m.group(1).startswith("https://play.google.com/store/apps/details?id=com.moveit.companion"))

if __name__ == "__main__": unittest.main()
