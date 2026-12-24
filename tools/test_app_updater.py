"""Phase 5 (app updater). SOURCE-STRUCTURE checks: they read the C# as text, they are not a compile and prove nothing about Windows or winget.
The behavioural rules (version compare, reading winget's table, update check) are in `MoveIt.exe --selftest` (src/App/SelfTestUpdater.cs)."""
import re, unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
def src(p): return (ROOT / p).read_text(encoding="utf-8-sig")

def body(text, signature):
    i = text.index(signature); j = text.index("{", i); depth = 0
    for k in range(j, len(text)):
        depth += (text[k] == "{") - (text[k] == "}")
        if depth == 0: return text[j:k + 1]
    raise AssertionError("unbalanced braces after " + signature)

class OneParser(unittest.TestCase):
    ui, auto = src("src/Updates/AppUpdatesUi.cs"), src("src/Updates/AutoUpdates.cs")
    def test_table_is_read_in_one_place(self):
        self.assertRegex(self.ui, r"static List<AppUpd> ParseWinget\(string output\) => AppUpdateScan\.Parse\(output\)")
        self.assertNotIn("upgrades? available", self.ui)       # the old second parser is gone
        self.assertIn("upgrades? available", src("src/Updates/AppUpdateScan.cs"))
    def test_unreadable_output_is_not_no_updates(self):
        self.assertNotIn("Trim().Length < 400", self.ui)
        self.assertIn("scan.Reading == ScanReading.NoUpdates", self.ui)
        s = src("src/Updates/AppUpdateScan.cs")
        self.assertIn("ScanReading.Unreadable", s); self.assertIn("dropped++", s)
    def test_ui_shows_the_unclear_and_unreadable_counts(self):
        for need in ("VerText(", "scan.Dropped", "scan.UnknownVersionApps", "x.Order != VersionOrder.Newer"): self.assertIn(need, self.ui)

class AutoUpdatesStayCareful(unittest.TestCase):
    auto = src("src/Updates/AutoUpdates.cs")
    def test_background_updates_only_clear_updates(self):
        self.assertEqual(len(re.findall(r"Order == VersionOrder\.Newer", self.auto)), 2)   # the app loop and the maker-app loop

class UpdateIsChecked(unittest.TestCase):
    ui = src("src/Updates/AppUpdatesUi.cs")
    def test_updated_needs_the_version_read_back(self):
        run = body(self.ui, "static async Task<(bool Ok, string Message)> RunWingetUpdate")
        self.assertIn("VerifyUpdated(id, available, ct)", run)
        ver = body(self.ui, "static async Task<(bool Ok, string Message)> VerifyUpdated")
        for need in ('"list"', "AppUpdateScan.ListedVersion", "AppUpdateScan.Verify", "UpdateCheck.StillOld", "UpdateCheck.Confirmed"): self.assertIn(need, ver)
        self.assertEqual(ver.count('(true, "Updated")'), 1)      # the plain word "Updated" has one door: a confirmed version
    def test_every_app_update_path_passes_the_offered_version(self):
        self.assertIn("available: r.a.Available", self.ui)
        self.assertIn("new BgJob(r.a.Name, r.a.Id, false, r.a.Available)", self.ui)
        self.assertIn("new BgJob(a.Name, a.Id, false, a.Available)", src("src/Updates/AskUpdates.cs"))
        bg = src("src/Updates/BackgroundUpdates.cs")
        self.assertIn("string? Available = null", bg); self.assertIn("job.Install, job.Available", bg)
    def test_history_is_bounded_and_has_the_target_version(self):
        h = body(self.ui, "static void AddUpdateHistory")
        self.assertIn("TrimHistory", h); self.assertIn('"to " + available', h)

class StoreApps(unittest.TestCase):
    def test_store_apps_link_is_in_every_edition(self):
        links = body(src("src/Updates/AppUpdatesUi.cs"), "UIElement UpdateLinks()")
        self.assertIn("ms-windows-store://downloadsandupdates", links); self.assertNotIn("IsStore", links)
    def test_scan_still_asks_only_the_winget_source(self):
        self.assertIn('"upgrade", "--source", "winget"', src("src/Updates/AppUpdatesUi.cs"))   # Store apps are the Store's job, never "updated" by winget here

class SelfCheck(unittest.TestCase):
    def test_registered_and_partial(self):
        self.assertIn("AppUpdaterCheck()", src("src/App/SelfTest.cs"))
        self.assertIn("static partial class SelfTest", src("src/App/SelfTestUpdater.cs"))

if __name__ == "__main__": unittest.main()
