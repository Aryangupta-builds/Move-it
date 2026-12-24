import unittest, android_checks as ac

def manifest(perms=(), comps=()):
    p = "".join(f'<uses-permission android:name="android.permission.{x}" />' for x in perms)
    c = "".join(f'<receiver android:name=".{x}" />' for x in comps)
    return f"<manifest>{p}<application>{c}</application></manifest>"

class Manifest(unittest.TestCase):
    def test_complete(self):
        self.assertEqual(ac.check_manifest(manifest(ac.MIGRATION_PERMISSIONS, ac.MIGRATION_COMPONENTS)), [])
    def test_missing_permission(self):
        perms = [p for p in ac.MIGRATION_PERMISSIONS if p != "READ_CALL_LOG"]
        self.assertEqual(len(ac.check_manifest(manifest(perms, ac.MIGRATION_COMPONENTS))), 1)
    def test_missing_component(self):
        comps = [c for c in ac.MIGRATION_COMPONENTS if c != "InstallReceiver"]
        self.assertEqual(len(ac.check_manifest(manifest(ac.MIGRATION_PERMISSIONS, comps))), 1)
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

class OneBuild(unittest.TestCase):
    def test_flavors_are_caught(self): self.assertTrue(ac.check_one_build("productFlavors { create(\"store\") }"))
    def test_plain_is_fine(self): self.assertEqual(ac.check_one_build("android { }"), [])

class RepoState(unittest.TestCase):
    """the real files in this repository"""
    def gradle(self): return (ac.ROOT / ac.GRADLE).read_text(encoding="utf-8")
    def test_real_gradle_versioncode(self): self.assertEqual(ac.check_version_code(self.gradle()), [])
    def test_real_gradle_is_one_build(self): self.assertEqual(ac.check_one_build(self.gradle()), [])
    def test_no_store_manifest_or_store_code(self):
        self.assertFalse((ac.ROOT / "android-companion/app/src/store").exists())
        for f in (ac.ROOT / "android-companion/app/src/main/kotlin").rglob("*.kt"):
            text = f.read_text(encoding="utf-8")
            self.assertNotIn("Distribution.FULL", text, f.name)
            self.assertNotIn("FULL_MIGRATION", text, f.name)
    def test_real_manifest_has_every_migration_permission(self):
        text = (ac.ROOT / "android-companion/app/src/main/AndroidManifest.xml").read_text(encoding="utf-8")
        self.assertEqual(ac.check_manifest(text), [])
    def test_website_play_link_is_empty_or_the_real_listing(self):
        js = (ac.ROOT / "website/site.js").read_text(encoding="utf-8")
        m = re.search(r"var PLAY_URL='([^']*)'", js)
        self.assertIsNotNone(m, "PLAY_URL not found in website/site.js")
        self.assertTrue(m.group(1) == "" or m.group(1).startswith("https://play.google.com/store/apps/details?id=com.moveit.companion"))

import re
if __name__ == "__main__": unittest.main()
