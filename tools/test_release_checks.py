import unittest, release_checks as rc

CS = "<Version>2.0.0</Version><AssemblyVersion>2.0.0.0</AssemblyVersion><FileVersion>2.0.0.0</FileVersion>"
ISS = '#define AppVer "2.0.0"'
GR = 'versionName = "2.0.0"'

class Versions(unittest.TestCase):
    def test_all_agree(self):
        self.assertEqual(rc.check_versions(rc.collect_versions(CS, ISS, GR), "v2.0.0"), [])
    def test_android_mismatch(self):
        errs = rc.check_versions(rc.collect_versions(CS, ISS, 'versionName = "1.9.0"'), "v2.0.0")
        self.assertTrue(any("android" in e for e in errs))
    def test_tag_mismatch(self):
        self.assertTrue(rc.check_versions(rc.collect_versions(CS, ISS, GR), "v2.0.1"))
    def test_bad_tag_and_missing(self):
        self.assertTrue(rc.check_versions(rc.collect_versions(CS, ISS, GR), "release-2"))
        self.assertTrue(rc.check_versions(rc.collect_versions(CS, "", GR)))

H = "a" * 64; C = "b" * 40
class Pins(unittest.TestCase):
    good = {"CLOUDFLARED_VERSION": "2025.1.0", "CLOUDFLARED_WINDOWS_AMD64_SHA256": H, "CLOUDFLARED_ANDROID_COMMIT": C}
    unset = {k: "UNSET" for k in good}
    def test_good(self): self.assertEqual(rc.validate_pins(self.good, True), [])
    def test_unset_ok_on_branch_error_on_release(self):
        self.assertEqual(rc.validate_pins(self.unset, False), [])
        self.assertEqual(len(rc.validate_pins(self.unset, True)), 3)
    def test_malformed_always_error(self):
        self.assertTrue(rc.validate_pins({**self.good, "CLOUDFLARED_WINDOWS_AMD64_SHA256": "abc"}, False))
        self.assertTrue(rc.validate_pins({**self.good, "CLOUDFLARED_VERSION": "latest"}, False))
    def test_missing_key(self): self.assertTrue(rc.validate_pins({}, False))
    def test_parse(self): self.assertEqual(rc.parse_pins("# c\nA=1\n\nB = 2"), {"A": "1", "B": "2"})

class Signer(unittest.TestCase):
    def test_empty_rejected(self): self.assertTrue(rc.signer_pinned('const string SourceSignerSubject = "";'))
    def test_set_ok(self): self.assertEqual(rc.signer_pinned('const string SourceSignerSubject = "CN=Example Publisher, O=Example, C=US";'), [])
    def test_missing(self): self.assertTrue(rc.signer_pinned("nothing here"))
    def test_env_pins_when_source_empty(self): self.assertEqual(rc.signer_pinned('const string SourceSignerSubject = "";', "CN=Example Publisher, O=Example, C=US"), [])
    def test_env_wins(self): self.assertEqual(rc.pinned_subject('const string SourceSignerSubject = "CN=Old";', " CN=New "), "CN=New")
    def test_blank_env_ignored(self): self.assertTrue(rc.signer_pinned('const string SourceSignerSubject = "";', "   "))
    def test_subject_keeps_commas(self): self.assertEqual(rc.pinned_subject("", "CN=A, O=B, C=US"), "CN=A, O=B, C=US")

class Notes(unittest.TestCase):
    log = "# Changelog\n\n## [2.0.0] - 2026-01-01\n- first\n- second\n\n## [1.9.0]\n- old\n"
    def test_found(self): self.assertEqual(rc.release_notes(self.log, "v2.0.0"), "- first\n- second")
    def test_missing(self): self.assertIsNone(rc.release_notes(self.log, "3.0.0"))
    def test_empty_section(self): self.assertIsNone(rc.release_notes("## 2.0.0\n\n## 1.0.0\n- x", "2.0.0"))

if __name__ == "__main__": unittest.main()
