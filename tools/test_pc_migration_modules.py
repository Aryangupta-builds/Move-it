"""Source checks for the Bluetooth / personalization / orchestrator modules. Run: python -m unittest discover -s tools -p "test_*.py" """
import pathlib, re, unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(p):
    return (ROOT / p).read_text(encoding="utf-8")


class Bluetooth(unittest.TestCase):
    def test_never_touches_pairing_keys_or_registry(self):
        for p in ("src/Migration/BluetoothMigration.cs", "src/Migration/BluetoothRepairUi.cs"):
            s = read(p)
            for bad in ("BTHPORT", "Registry", "LinkKey", "reg.exe", "Process.Start"):
                self.assertNotIn(bad, s, f"{p} must not contain {bad}")

    def test_uses_store_safe_winrt_only(self):
        s = read("src/Migration/BluetoothMigration.cs")
        self.assertIn("Windows.Devices.Enumeration", s)
        self.assertIn("GetDeviceSelectorFromPairingState", s)
        self.assertIn("ms-settings:bluetooth", s)

    def test_no_new_manifest_capability(self):
        m = read("store/Package.appxmanifest.template")
        self.assertNotIn("DeviceCapability", m)
        self.assertNotIn('Name="bluetooth"', m)

    def test_received_list_is_bounded(self):
        s = read("src/Migration/BluetoothMigration.cs")
        self.assertIn("MaxDevices", s)
        self.assertIn("1024 * 1024", s)


class Personalization(unittest.TestCase):
    def test_hkcu_only_allow_list(self):
        s = read("src/Migration/DesktopPersonalization.cs")
        self.assertNotIn("LocalMachine", s)
        self.assertNotIn("HKEY_LOCAL_MACHINE", s)
        self.assertNotIn("Process.Start", s)
        self.assertEqual(len(re.findall(r"Registry\.CurrentUser", s)), len(re.findall(r"Registry\.", s)))

    def test_undo_is_written_before_changes(self):
        s = read("src/Migration/DesktopPersonalization.cs")
        self.assertLess(s.index("File.WriteAllText(LogPath"), s.index("Write(e, it.Value)"))

    def test_wired_into_desktop_look(self):
        d = read("src/Migration/DesktopLook.cs")
        self.assertIn("DesktopPersonalization.WriteTo(dir)", d)
        self.assertIn("DesktopPersonalization.Undo()", d)
        self.assertIn("DesktopPersonalization.CanUndo()", d)
        self.assertIn("DesktopPersonalization.Apply(", read("src/Migration/DesktopLookUi.cs"))


class Wiring(unittest.TestCase):
    def test_bluetooth_checkbox_everywhere(self):
        for p in ("src/App/MainWindow.xaml", "src/App/MainWindow.xaml.cs", "src/Transfer/CategorySizes.cs"):
            self.assertIn("Bluetooth", read(p), p)
        self.assertEqual(read("src/App/MainWindow.xaml.cs").count("CbDesktopLook, CbBluetooth"), 2)

    def test_one_chained_offer_after_receive(self):
        self.assertIn("OfferAfterReceive(", read("src/Transfer/RxMultiUi.cs"))
        self.assertIn("OfferAfterReceive(", read("src/App/MainWindow.xaml.cs"))


if __name__ == "__main__":
    unittest.main()


class AppCategories(unittest.TestCase):
    def test_categorizer_is_pure_and_wired(self):
        s = read("src/Migration/AppCategorizer.cs")
        for bad in ("Process", "Registry", "File."):
            self.assertNotIn(bad, s)
        for name in ("AutoInstallable", "Portable", "ManualAction", "InstallPriority", "Batches"):
            self.assertIn(name, s)
        self.assertIn("AppLimits.NoteFor", s)
        self.assertIn("AppCategorizer.Summary", read("src/Migration/SoftwareUi.cs"))
        self.assertIn("NoteFor(AppEntry", read("src/Migration/AppsRestore.cs"))


class SettingsCatalog(unittest.TestCase):
    def test_new_entries_are_safe(self):
        s = read("src/Migration/AppsRestore.cs")
        for key in ('"brave"', '"vivaldi"', '"powertoys"', '"sublime"', '"terminalpreview"'):
            self.assertIn(key, s)
        # never a login / cookie / key store in the catalog
        for bad in ("Login Data", "Cookies", "Local State", "key4.db", "logins.json", ".ssh", "places.sqlite"):
            self.assertNotIn(bad, s.split("public static string Target")[0])
        # every secret-prone new app is checked for secrets
        self.assertRegex(s, r'new\("powertoys".*?, true, new AppSettingItem')
        self.assertRegex(s, r'new\("sublime".*?, true, new AppSettingItem')

    def test_browser_senders_match_catalog(self):
        m = read("src/Migration/Migration.cs")
        self.assertIn('DestPrefix = "Browser/Brave"', m)
        self.assertIn('DestPrefix = "Browser/Vivaldi"', m)


class CompressionSkip(unittest.TestCase):
    def test_already_compressed_formats_are_skipped(self):
        s = read("src/Transfer/Compression.cs")
        for ext in (".zip", ".mp4", ".jpg", ".pdf", ".7z", ".mkv", ".msix"):
            self.assertIn(f'"{ext}"', s)


class Report(unittest.TestCase):
    def test_sender_and_receiver_sections_are_wired(self):
        r = read("src/Migration/MigrationReport.cs")
        for g in ("Transferred", "Verified", "Skipped junk", "Installed", "Auto-applied", "Needs a manual step"):
            self.assertIn(g, r)
        w = read("src/App/MainWindow.xaml.cs")
        self.assertIn("MigrationReport.Sender(", w)
        self.assertIn("+ migSection);", w)
        self.assertIn("junkN, junkB);", w)
        self.assertIn("MigrationReport.Record(", read("src/Migration/DesktopLookUi.cs"))
        self.assertIn("MigrationReport.Record(", read("src/Migration/BluetoothRepairUi.cs"))

    def test_report_holds_no_file_contents(self):
        r = read("src/Migration/MigrationReport.cs")
        for bad in ("ReadAllText", "ReadAllBytes", "Registry"):
            self.assertNotIn(bad, r)

    def test_installs_feed_the_report(self):
        self.assertIn("ReportGroup.Installed", read("src/Migration/BulkInstallUi.cs"))
        a = read("src/Migration/AppsRestoreUi.cs")
        self.assertIn("MigrationReport.Begin()", a)
        self.assertIn("MigrationReport.SaveReceiver()", a)


class ConflictPolicyAndSearch(unittest.TestCase):
    def test_policy_enum_matches_wizard_order(self):
        s = read("src/Migration/MigrationOrchestrator.cs")
        self.assertIn("ConflictPolicy { SkipIdentical, KeepBoth, ReplaceWithBackup, AskEach }", s)

    def test_only_migrations_follow_the_policy(self):
        c = read("src/Transfer/ConflictUi.cs")
        self.assertIn("bool migration = false", c)
        self.assertIn("!migration ? ConflictPolicy.AskEach", c)
        self.assertIn("rx?.Plan != null", read("src/App/MainWindow.xaml.cs"))

    def test_replace_policy_still_makes_a_verified_backup(self):
        c = read("src/Transfer/ConflictUi.cs")
        self.assertLess(c.index("ConflictPolicy.ReplaceWithBackup) r ="), c.index("BackupService.Verify"))

    def test_wizard_saves_policy_and_apps_have_search(self):
        self.assertIn("MigrationPrefs.Conflicts =", read("src/Migration/MigrationWizardUi.cs"))
        self.assertIn('PlaceholderText = "Search apps"', read("src/Migration/AppsRestoreUi.cs"))


class Brain(unittest.TestCase):
    def test_brain_is_pure_and_offline(self):
        s = read("src/Migration/MoveItBrain.cs")
        for bad in ("HttpClient", "Process.Start", "Registry", "BTHPORT"):
            self.assertNotIn(bad, s)
        self.assertIn("static MigrationPlan Plan(BrainInput i)", s)

    def test_bluetooth_gate_covers_both_laptops_and_off_state(self):
        s = read("src/Migration/MoveItBrain.cs")
        self.assertIn("this laptop has no Bluetooth adapter", s)
        self.assertIn("no adapter on the new PC", s)
        self.assertIn("BluetoothState.Off", s)
        self.assertIn("BluetoothAdapter.GetDefaultAsync", s)
        self.assertIn("hasBt", read("src/Migration/MigrationWizardUi.cs"))

    def test_os_matrix_has_all_routes_and_blocks_win10_shell_blobs(self):
        s = read("src/Migration/MoveItBrain.cs")
        for r in ("Win10To11", "Win11To11", "Win10To10", "Win11To10"):
            self.assertIn(r, s)
        for b in ("Taskband", "StartMenuInit", "TaskbarSmallIcons"):
            self.assertIn(b, s)
        self.assertIn("build >= 22000", s)

    def test_blocked_blobs_are_not_in_the_personalization_allow_list(self):
        p = read("src/Migration/DesktopPersonalization.cs")
        for b in ("Taskband", "StartMenuInit", "TaskbarSmallIcons"):
            self.assertNotIn('"' + b + '"', p)


class ZeroJunk(unittest.TestCase):
    def test_new_junk_kinds_have_title_and_reason(self):
        s = read("src/Migration/MigrationRules.cs")
        for k in ("Cache", "Log", "Backup", "ZeroByte", "Installer", "DuplicateCopy", "UpdateLeftover"):
            self.assertIn("JunkKind." + k + " =>", s, k)

    def test_caches_only_inside_appdata_and_build_dirs_need_a_project_file(self):
        s = read("src/Migration/MigrationRules.cs")
        self.assertIn("if (InAppData(path)) foreach (var x in CacheDirs)", s)
        for needle in ("pyvenv.cfg", "*.csproj", "Cargo.toml", "package.json"):
            self.assertIn(needle, s)

    def test_duplicates_need_an_identical_original_and_empty_markers_stay(self):
        s = read("src/Migration/MigrationRules.cs")
        self.assertIn("SequenceEqual", s)
        self.assertIn('__init__.py', s)
        self.assertIn("DuplicateCompareMax", s)

    def test_scanner_passes_length_for_zero_byte_rule(self):
        self.assertIn("MigrationJunk.OfFile(e, jl)", read("src/Migration/Migration.cs"))


class OnDemand(unittest.TestCase):
    def test_store_never_downloads_and_hash_is_checked(self):
        s = read("src/Network/OnDemandBinaries.cs")
        self.assertIn("!StoreEdition.IsStore", s)
        self.assertIn("PinnedSha256", s)
        self.assertIn("DownloadPinnedAsync(CloudflaredUrl(PinnedVersion)!, CloudflaredPath, GlobalLinkSupport.PinnedSha256", s)   # the tunnel program is always checked against ITS pin
        self.assertIn("File.Move(part, dest, true)", s)   # the one place a downloaded file is kept
        self.assertLess(s.index("pinnedSha256, StringComparison"), s.index("File.Move(part"))   # ... and only after the hash compare
        self.assertIn("https://github.com/cloudflare/cloudflare/".replace("cloudflare/cloudflare", "cloudflare/cloudflared"), s)

    def test_downloaded_file_still_goes_through_the_pin_check(self):
        q = read("src/Network/QuickTunnel.cs")
        self.assertIn("OnDemandBinaries.CloudflaredPath", q)
        self.assertIn("GlobalLinkSupport.Check(out var exe, force: true)", q)


class HandshakeAndAuto(unittest.TestCase):
    def test_capabilities_travel_in_the_probe_and_old_peers_are_tolerated(self):
        t = read("src/Transfer/Transfer.cs")
        for k in ('pinfo["bt"]', 'pinfo["build"]', 'pinfo["drives"]', 'Int("bt", 0)', 'Drives = r.TryGetProperty("drives"'):
            self.assertIn(k, t)
        b = read("src/Migration/MoveItBrain.cs")
        self.assertIn("DrivesKnown", b)
        self.assertIn("!i.Target.DrivesKnown", b)

    def test_wizard_shows_brain_reasons_and_checks_the_other_laptop(self):
        w = read("src/Migration/MigrationWizardUi.cs")
        self.assertIn("MoveItBrain.Plan(", w)
        self.assertIn("DeviceCapabilities.FromPeer(", w)

    def test_auto_placement_asks_nothing_when_a_safe_place_exists(self):
        p = read("src/Migration/PlacementUi.cs")
        self.assertIn("MigrationPrefs.Mode == MigrationMode.Auto", p)
        self.assertIn('"Migrated"', p)
        self.assertLess(p.index("MigrationMode.Auto"), p.index("Where should the data go?"))

    def test_manual_taskbar_prompt_uses_the_allow_list(self):
        u = read("src/Migration/DesktopLookUi.cs")
        self.assertIn("AskTaskbarAlignment", u)
        self.assertIn("SetTaskbarAlignment", u)
        d = read("src/Migration/DesktopPersonalization.cs")
        self.assertIn('Name = "TaskbarAl"', d)

    def test_report_prints_the_junk_badge(self):
        self.assertIn("MoveItBrain.JunkBadge", read("src/Migration/MigrationReport.cs"))
