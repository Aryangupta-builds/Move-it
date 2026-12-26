"""Source-level checks of one-click bulk install. They read the C# files as text: they are NOT a C# compile and NOT a Windows run.
The same rules are checked for real by `MoveIt.exe --selftest` (src/App/SelfTestBulk.cs)."""
import re, unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
def src(p): return (ROOT / p).read_text(encoding="utf-8-sig")

class Catalog(unittest.TestCase):
    rows = re.findall(r'new\("([^"]+)", "([^"]+)", "([^"]+)"', src("src/Migration/BulkCatalog.cs"))
    def test_rows_found(self): self.assertGreaterEqual(len(self.rows), 20)
    def test_ids_valid_and_unique(self):
        ids = [r[2] for r in self.rows]
        for i in ids: self.assertRegex(i, r"^[A-Za-z0-9][A-Za-z0-9._+\-]{1,126}$")
        self.assertEqual(len(ids), len({i.lower() for i in ids}))
    def test_no_second_elevation_list(self):
        self.assertNotIn("NeverElevated", src("src/Migration/BulkInstall.cs"))
        self.assertIn("RefusesElevation", src("src/Migration/BulkInstall.cs"))
    def test_spotify_refuses_admin(self):
        self.assertRegex(src("src/Migration/BulkCatalog.cs"), r'"Spotify.Spotify", RefusesElevation: true')

class Engine(unittest.TestCase):
    e = src("src/Migration/BulkInstall.cs")
    def test_batch_sized_by_real_length(self):
        self.assertIn("FitBatch(jobs, mode)", self.e); self.assertNotIn("Take(MaxBatch).ToList();   // the script", self.e)
    def test_unverified_state(self):
        self.assertIn("Unverified", self.e); self.assertIn("AfterVerify", self.e)
    def test_no_shell_no_interactive(self):
        self.assertNotIn("--interactive", self.e); self.assertNotIn("cmd.exe", self.e); self.assertNotIn("Invoke-Expression", self.e)
        self.assertIn("Winget.HiddenStart", self.e); self.assertIn("ValidId", self.e)   # arguments go one by one through the launch policy

class Store(unittest.TestCase):
    def test_catalog_is_not_gated_by_edition(self):
        s = src("src/App/StoreEdition.cs"); self.assertNotIn("ShowAppCatalog", s); self.assertNotIn("CatalogShown", s)
    def test_store_has_bulk_elevation_through_the_same_gate(self):
        self.assertRegex(src("src/App/StoreEdition.cs"), r"BulkElevation\] = \(FeatureState\.NeedsPermission, FeatureState\.NeedsPermission\)")
    def test_updater_opens_no_window_per_app(self):
        u = src("src/Updates/AppUpdatesUi.cs"); self.assertNotIn("RunWingetInWindow", u); self.assertNotIn('"--interactive"', u)

# ---------------------------------------------------------------------------------------------------------------------------------------
# Phase 4.2. Still SOURCE-STRUCTURE checks: they read the C# as text. They prove how the code is put together, not what Windows or a real
# installer does, and they are not a C# compile. The behavioural rules (pure functions called with fixed inputs) are in `MoveIt.exe --selftest`.
# ---------------------------------------------------------------------------------------------------------------------------------------
def cs_files():
    return {str(p.relative_to(ROOT)).replace("\\", "/"): p.read_text(encoding="utf-8-sig") for p in (ROOT / "src").rglob("*.cs")}

def method_body(text, signature):
    i = text.index(signature); depth = 0; j = text.index("{", i)
    for k in range(j, len(text)):
        depth += (text[k] == "{") - (text[k] == "}")
        if depth == 0: return text[j:k + 1]
    raise AssertionError("unbalanced braces after " + signature)

class StoreCatalogGate(unittest.TestCase):
    files = cs_files()
    def test_one_list_for_both_editions(self):
        users = [f for f, t in self.files.items() if "BulkCatalog.Entries" in t]
        self.assertEqual(sorted(users), ["src/App/SelfTestBulk.cs"])
        self.assertIn("All => Entries", self.files["src/Migration/BulkCatalog.cs"])
        for f, t in self.files.items():
            self.assertNotIn("AllowedInEdition", t, f); self.assertNotIn("CatalogShown", t, f)
    def test_install_flow_still_needs_the_winget_agreement(self):
        flow = method_body(self.files["src/Migration/BulkInstallUi.cs"], "async Task<bool> BulkInstallFlow")
        self.assertIn("WingetConsent", flow)
    def test_catalog_jobs_are_marked_and_restore_jobs_are_not(self):
        self.assertIn("FromCatalog = true", self.files["src/Migration/BulkCatalog.cs"])
        ui = self.files["src/Migration/AppsRestoreUi.cs"]
        self.assertIn("App.ToJob()", ui)
        self.assertNotIn("FromCatalog", ui)   # the old laptop's apps are never marked as catalog apps
    def test_no_catalog_entry_claims_to_be_validated(self):
        # nobody has run these ids / silent installs on a real PC; flip Validated only after doing so (docs/BULK_INSTALL.md)
        self.assertNotRegex(self.files["src/Migration/BulkCatalog.cs"], r"Validated:\s*true")
    def test_setup_edition_table_not_regressed(self):
        rows = dict(re.findall(r"\[StoreFeature\.(\w+)\]\s*=\s*\(FeatureState\.(\w+),\s*FeatureState\.(\w+)\)", self.files["src/App/StoreEdition.cs"]) and
                    [(m[0], m[1:]) for m in re.findall(r"\[StoreFeature\.(\w+)\]\s*=\s*\(FeatureState\.(\w+),\s*FeatureState\.(\w+)\)", self.files["src/App/StoreEdition.cs"])])
        self.assertEqual(rows["BulkElevation"], ("NeedsPermission", "NeedsPermission"))
        self.assertEqual(rows["WingetInstall"], ("Full", "NeedsPermission"))   # the old laptop's apps stay installable in the Store edition
        self.assertEqual(rows["AppUpdater"][0], "Full")

class QueueAndStates(unittest.TestCase):
    files = cs_files()
    def test_one_queue_one_dedupe_key(self):
        e = self.files["src/Migration/BulkInstall.cs"]
        self.assertIn('seen.Add(j.Source + "/" + j.Id)', e)   # package identity, never the display name
        self.assertNotIn("j.Name", method_body(e, "public static int RemoveDuplicates"))
        self.assertIn("BulkPlan.RemoveDuplicates(jobs)", self.files["src/Migration/BulkInstallUi.cs"])
    def test_catalog_hides_what_the_restore_list_already_has(self):
        self.assertRegex(self.files["src/Migration/AppsRestoreUi.cs"], r"BulkCatalog\.All\.Where\(a => !ids\.Contains\(a\.Id, StringComparer\.OrdinalIgnoreCase\)\)")
    def test_one_label_table_and_unverified_is_not_failed(self):
        e = self.files["src/Migration/BulkInstall.cs"]
        self.assertIn('BulkState.Unverified => "Finished, not confirmed"', e)
        self.assertIn("BulkText(BulkState s) => BulkPlan.Label(s)", self.files["src/Migration/BulkInstallUi.cs"])
        self.assertNotIn('"Installed"', self.files["src/Migration/BulkInstallUi.cs"].replace("Group(\"Installed\"", ""))
    def test_installed_needs_a_confirming_list(self):
        conclude = method_body(self.files["src/Migration/BulkInstall.cs"], "static async Task Conclude")
        self.assertIn("Winget.CheckAsync", conclude); self.assertIn("BulkPlan.AfterVerify(listed)", conclude)
        self.assertNotIn("BulkState.Failed; note = \"The installer finished", conclude)
    def test_counters_come_from_the_states(self):
        ui = self.files["src/Migration/BulkInstallUi.cs"]
        self.assertIn("BulkPlan.Counts(todo)", ui); self.assertIn("not confirmed", ui)
    def test_retry_asks_winget_before_installing_again(self):
        flow = method_body(self.files["src/Migration/BulkInstallUi.cs"], "async Task<bool> BulkInstallFlow")
        # the list that goes to the next BulkProgress run is the one Reverify returns, never the raw CanRetry list
        self.assertIn("todo = await BulkEngine.Reverify(retry", flow)
        self.assertNotRegex(flow, r"todo = jobs\.Where\(j => j\.CanRetry\)")
        rev = method_body(self.files["src/Migration/BulkInstall.cs"], "public static async Task<List<BulkJob>> Reverify")
        self.assertIn("Winget.CheckAsync", rev); self.assertIn("BulkPlan.RetryDecision", rev)

class LaunchPolicy(unittest.TestCase):
    files = cs_files()
    def test_no_interactive_winget_anywhere(self):
        for f, t in self.files.items():
            if f in ("src/Migration/AppsRestore.cs", "src/App/SelfTestBulk.cs"): continue   # the guard itself and the check that proves it
            self.assertNotRegex(t, r'"--interactive"|"-i"', f)
    def test_install_and_update_paths_use_the_one_launch_policy(self):
        self.assertIn('Winget.HiddenStart("winget", args)', self.files["src/Migration/BulkInstall.cs"])
        self.assertIn("HiddenStart(\"winget\", args)", self.files["src/Migration/AppsRestore.cs"])
        upd = self.files["src/Updates/AppUpdatesUi.cs"]
        self.assertIn("Winget.HiddenStart(WingetExe()", method_body(upd, "static async Task<(bool Ok, string Message)> RunWingetHidden"))
        self.assertNotIn("RunWingetInWindow", upd)
    def test_store_updater_runs_the_hidden_path(self):
        self.assertIn("await RunWingetHidden(id, ct, report, install)", self.files["src/Updates/AppUpdatesUi.cs"])
        self.assertNotRegex(self.files["src/Updates/AppUpdatesUi.cs"], r"IsStore\s*\?\s*await RunWinget")
    def test_open_winget_window_is_the_same_in_both_editions(self):
        u = self.files["src/Updates/AppUpdatesUi.cs"]
        self.assertIn("if (Regex.IsMatch(r.a.Id", u); self.assertNotIn("!StoreEdition.IsStore && Regex", u)
    def test_winget_consent_is_the_same_in_both_editions(self):
        s = self.files["src/App/StoreEdition.cs"]
        self.assertIn("WingetMayRun(bool consented) => consented", s)
        ui = self.files["src/App/StoreEditionUi.cs"]
        self.assertIn("if (StoreEdition.WingetConsented) return true;", ui); self.assertNotIn("!StoreEdition.IsStore ||", ui)
    def test_no_script_that_accepts_package_terms_by_itself(self):
        self.assertNotIn("winget import", self.files["src/Transfer/Transfer.cs"])
    def test_guard_refuses_interactive_for_every_edition(self):
        g = method_body(self.files["src/Migration/AppsRestore.cs"], "public static ProcessStartInfo HiddenStart")
        for need in ("IsNoninteractive", "throw new ArgumentException", "UseShellExecute = false", "CreateNoWindow = true", "ArgumentList.Add"): self.assertIn(need, g)

class ElevatedChannel(unittest.TestCase):
    files = cs_files()
    def test_batch_is_sized_by_the_real_limit(self):
        fit = method_body(self.files["src/Migration/BulkInstall.cs"], "public static List<BulkJob> FitBatch")
        self.assertIn("ElevatedPs.Fits(Script(", fit); self.assertIn("Take(MaxBatch)", fit)
        self.assertIn("const int MaxBatch = 120", self.files["src/Migration/BulkInstall.cs"])
        ps = self.files["src/Updates/ElevatedPs.cs"]
        self.assertIn("MaxCommandChars = 30000", ps); self.assertIn("-EncodedCommand", ps); self.assertIn("throw new InvalidOperationException", ps)
    def test_elevated_script_keeps_its_protections(self):
        e = self.files["src/Migration/BulkInstall.cs"]
        script = method_body(e, "public static string Script")
        self.assertIn("BulkPlan.Args(", script)          # id, source and version are validated for every job
        self.assertIn("ElevatedPs.Q(", script)           # quoted, control characters refused
        self.assertNotIn("Invoke-Expression", script); self.assertNotIn("LOCALAPPDATA", script)
        self.assertIn('WriteLineAsync("stop")', e)        # the only thing the pipe sends to the elevated side
        self.assertEqual(len(re.findall(r"writer\.WriteLine", e)), 1)
    def test_phase42_self_check_is_registered(self):
        self.assertIn("BulkRulesCheck()", self.files["src/App/SelfTest.cs"])

class DocsMatchCatalog(unittest.TestCase):
    def test_every_catalog_id_is_listed_in_the_doc_and_nothing_else(self):
        ids = {r[2] for r in Catalog.rows}
        doc = src("docs/BULK_INSTALL.md")
        listed = set(re.findall(r"^\| `([A-Za-z0-9][A-Za-z0-9._+\-]+)` \|", doc, re.M))
        self.assertEqual(ids, listed)

if __name__ == "__main__": unittest.main()
