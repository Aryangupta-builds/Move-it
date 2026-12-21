import unittest, xml.dom.minidom, store_manifest as sm
from pathlib import Path

TPL = (Path(__file__).resolve().parent.parent / "store/Package.appxmanifest.template").read_text(encoding="utf-8")
GOOD = {"IDENTITY_NAME": "Example.MoveIt", "PUBLISHER_DN": "CN=Example Publisher, O=Example, C=US", "PUBLISHER_DISPLAY_NAME": "Example & Co"}

class Manifest(unittest.TestCase):
    def test_version(self):
        self.assertEqual(sm.msix_version("2.0.0"), "2.0.0.0"); self.assertEqual(sm.msix_version("2.1.3.7"), "2.1.3.0")
        with self.assertRaises(ValueError): sm.msix_version("v2")
    def test_release_needs_every_value(self):
        self.assertEqual(len(sm.validate({k: "" for k in GOOD}, True)), 3)
        self.assertEqual(sm.validate(GOOD, True), [])
    def test_release_rejects_placeholders(self):
        self.assertTrue(sm.validate({**GOOD, "PUBLISHER_DN": "CN=PLACEHOLDER-NOT-FOR-RELEASE"}, True))
        self.assertTrue(sm.validate({**GOOD, "PUBLISHER_DN": "<PUBLISHER_DN>"}, True))
        self.assertTrue(sm.validate({**GOOD, "PUBLISHER_DN": "Example"}, True))
    def test_dry_run_allows_empty(self): self.assertEqual(sm.validate({k: "" for k in GOOD}, False), [])
    def test_render_is_valid_xml_with_escaping(self):
        xml_text = sm.render(TPL, GOOD, "2.0.0")
        d = xml.dom.minidom.parseString(xml_text.encode("utf-8"))
        ident = d.getElementsByTagName("Identity")[0]
        self.assertEqual(ident.getAttribute("Publisher"), GOOD["PUBLISHER_DN"]); self.assertEqual(ident.getAttribute("Version"), "2.0.0.0")
        self.assertEqual(d.getElementsByTagName("PublisherDisplayName")[0].firstChild.data, "Example & Co")
    def test_capabilities_are_the_justified_three(self):
        d = xml.dom.minidom.parseString(sm.render(TPL, GOOD, "2.0.0").encode("utf-8"))
        caps = sorted(c.getAttribute("Name") for t in ("Capability", "rescap:Capability") for c in d.getElementsByTagName(t))
        self.assertEqual(caps, ["internetClient", "privateNetworkClientServer", "runFullTrust"])
    def test_startup_task_id_matches_code(self):
        self.assertIn('TaskId="MoveItStartup"', TPL)
        self.assertIn('const string TaskId = "MoveItStartup"', (Path(__file__).resolve().parent.parent / "src/App/Startup.cs").read_text(encoding="utf-8"))

if __name__ == "__main__": unittest.main()
