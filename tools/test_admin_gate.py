"""Source checks for Phase 15 (administrator steps). Run: python -m unittest tools/test_admin_gate.py

The rule: every administrator step is started by AdminGate.Start (src/Updates/AdminGate.cs). Nothing else asks Windows for "runas".
There is no separately installed privileged companion (docs/store/PHASE15_ADMIN_COMPANION.md records why)."""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(p):
    return (ROOT / p).read_text(encoding="utf-8-sig")


def code_lines(text):
    """Lines of C# without whole-line comments and without a trailing ' // ...' comment."""
    out = []
    for line in text.splitlines():
        s = line.strip()
        if s.startswith("//") or s.startswith("///") or s.startswith("*") or s.startswith("/*"):
            continue
        out.append(re.split(r"\s//", line, maxsplit=1)[0])
    return "\n".join(out)


def cs_sources():
    return {str(p.relative_to(ROOT)).replace("\\", "/"): code_lines(p.read_text(encoding="utf-8-sig")) for p in (ROOT / "src").rglob("*.cs")}


class OneDoor(unittest.TestCase):
    files = cs_sources()

    def test_runas_is_only_in_the_gate_and_the_script_builder(self):
        hits = sorted(f for f, c in self.files.items() if '"runas"' in c.lower())   # the string Windows needs; RunAsync (a method name) is not it
        self.assertEqual(hits, ["src/Updates/AdminGate.cs", "src/Updates/ElevatedPs.cs"])

    def test_only_the_gate_starts_an_elevated_script(self):
        hits = sorted(f for f, c in self.files.items() if "ElevatedPs.Start(" in c)
        self.assertEqual(hits, ["src/Updates/AdminGate.cs", "src/Updates/SelfTestAdminGate.cs"])   # the self-check only reads FileName, it starts nothing
        for f, c in self.files.items():
            if f in ("src/Updates/AdminGate.cs",):
                continue
            self.assertNotIn("Process.Start(ElevatedPs", c, f)

    def test_every_call_site_names_its_step(self):
        want = {
            "src/Power/Hibernation.cs": ["AdminOp.HibernationSet"],
            "src/Network/FirewallRun.cs": ["AdminOp.FirewallAllow", "AdminOp.FirewallRemove"],
            "src/Disk/DiskRun.cs": ["AdminOp.DiskShrink"],
            "src/Migration/MigrationPlacement.cs": ["AdminOp.DiskNewDrive"],
            "src/Migration/BulkInstall.cs": ["AdminOp.BulkInstall"],
            "src/Updates/DriverGuard.cs": ["AdminOp.DriverInstall", "AdminOp.DriverRestore"],
            "src/Updates/DriverStale.cs": ["AdminOp.DriverCleanup"],
            "src/Updates/Drivers.cs": ["AdminOp.DriverInstall"],
        }
        for f, ops in want.items():
            for op in ops:
                self.assertIn(op, self.files[f], f + " " + op)

    def test_no_script_file_is_written_for_an_administrator_step(self):
        for f, c in self.files.items():
            self.assertNotIn("install.ps1", c, f)
            self.assertNotIn("newdrive.ps1", c, f)
            self.assertNotIn('-File \\"', c, f)

    def test_powershell_is_started_by_its_full_path(self):
        ps = self.files["src/Updates/ElevatedPs.cs"]
        self.assertIn("PowerShellPath", ps)
        self.assertIn("new ProcessStartInfo(PowerShellPath)", ps)
        self.assertNotIn('new ProcessStartInfo("powershell.exe")', ps)
        self.assertIn("Environment.SystemDirectory", ps)


class StepList(unittest.TestCase):
    gate = read("src/Updates/AdminGate.cs")
    store = read("src/App/StoreEdition.cs")

    def ops(self):
        body = re.search(r"public enum AdminOp\s*\{(.*?)\n\}", self.gate, re.S).group(1)
        return re.findall(r"^\s*(\w+),", body, re.M)

    def test_every_step_is_in_the_catalog_with_a_store_feature(self):
        ops = self.ops()
        self.assertGreaterEqual(len(ops), 9)
        features = set(re.findall(r"\[StoreFeature\.(\w+)\]\s*=\s*\(", self.store))
        for op in ops:
            m = re.search(r"\[AdminOp\." + op + r"\]\s*=\s*new\(StoreFeature\.(\w+),", self.gate)
            self.assertIsNotNone(m, op + " is not in the catalog")
            self.assertIn(m.group(1), features, op + " belongs to a feature that the Store table does not know (it would fail closed)")

    def test_steps_the_store_edition_does_not_support_stay_unsupported(self):
        for f in ("BulkElevation", "DriverInstall"):
            self.assertRegex(self.store, r"\[StoreFeature\." + f + r"\]\s*=\s*\(FeatureState\.\w+,\s*FeatureState\.NotSupported\)")

    def test_gate_refuses_what_it_must_never_run(self):
        low = self.gate.lower()
        for token in ("invoke-expression", "invoke-webrequest", "downloadstring", "set-mppreference", "set-netfirewallprofile", "netsh", "bcdedit", "-encodedcommand", "schtasks"):
            self.assertIn(token, low)
        self.assertIn("Path.GetFullPath(Path.Combine(systemDir, i.Program))", self.gate)
        self.assertIn("i.Args.Contains(args, StringComparer.Ordinal)", self.gate)

    def test_audit_keeps_no_paths_and_no_script_text(self):
        m = re.search(r"static void Audit\(AdminOp op, string outcome\)(.*?)\n    \}\n", self.gate, re.S)
        self.assertIsNotNone(m)
        self.assertIn("op + \" \" + outcome", m.group(1))
        self.assertNotIn("script", m.group(1).lower())

    def test_self_check_is_registered(self):
        self.assertIn("AdminGatePhase15Check()", read("src/App/SelfTest.cs"))


class NoCompanion(unittest.TestCase):
    """Decision recorded in docs/store/PHASE15_ADMIN_COMPANION.md: no always-privileged helper, no elevation capability."""

    def test_package_asks_for_no_elevation(self):
        manifest = read("store/Package.appxmanifest.template").lower()
        self.assertNotIn("allowelevation", manifest)
        self.assertNotIn("requireadministrator", manifest)
        self.assertNotIn("windows.service", manifest)

    def test_no_service_or_helper_project(self):
        proj = read("MoveIt.csproj")
        self.assertNotIn("ServiceBase", proj)
        for p in (ROOT / "src").rglob("*.cs"):
            t = p.read_text(encoding="utf-8-sig")
            self.assertNotIn(": ServiceBase", t, str(p))
            self.assertNotIn("sc create", t, str(p))
        self.assertFalse(list(ROOT.glob("**/*.Admin*.csproj")))

    def test_decision_is_documented_and_linked(self):
        doc = read("docs/store/PHASE15_ADMIN_COMPANION.md")
        for need in ("Decision", "AdminGate", "allowElevation", "Not verified", "When to revisit"):
            self.assertIn(need, doc)
        self.assertIn("PHASE15_ADMIN_COMPANION.md", read("docs/store/STORE_EDITION.md"))
        self.assertIn("Phase 15", read("CHANGELOG.md"))


if __name__ == "__main__":
    unittest.main()
