"""Source checks for Phase 8. Run: python -m unittest tools/test_store_features.py"""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(p):
    return (ROOT / p).read_text(encoding="utf-8")


class StoreFeatures(unittest.TestCase):
    def test_phase16_store_job_gets_the_release_tag(self):
        yml = (pathlib.Path(__file__).resolve().parents[1] / ".github/workflows/build.yml").read_text(encoding="utf-8")
        store = yml[yml.index("\n  store:"):]
        self.assertNotIn("steps.tag.outputs", store, "the store job has no 'tag' step: use needs.meta.outputs.tag")

    def test_only_the_update_channel_differs(self):
        # one product: the only feature that one edition lacks is the other edition's own updater
        import re
        src = read("src/App/StoreEdition.cs")
        rows = re.findall(r"\[StoreFeature\.(\w+)\]\s*=\s*\(FeatureState\.(\w+),\s*FeatureState\.(\w+)\)", src)
        self.assertTrue(rows)
        for name, direct, store in rows:
            if name == "GitHubUpdater":
                self.assertEqual((direct, store), ("Full", "NotSupported"))
            else:
                self.assertNotEqual(direct, "NotSupported", name)
                self.assertNotEqual(store, "NotSupported", name)

    def test_phase7_disk_change_is_permission_based_and_safe(self):
        src = read("src/App/StoreEdition.cs")
        self.assertRegex(src, r"\[StoreFeature\.DiskChange\]\s*=\s*\(FeatureState\.NeedsPermission,\s*FeatureState\.NeedsPermission\)")
        run = read("src/Disk/DiskRun.cs") + read("src/Migration/MigrationPlacement.cs")
        self.assertIn("-EncodedCommand", read("src/Updates/ElevatedPs.cs"))
        self.assertNotIn("Set-Content -Path $out", run)
        self.assertNotIn("newdrive.ps1", run)
        for banned in ("Remove-Partition", "Clear-Disk", "Initialize-Disk", "diskpart"):
            self.assertNotIn(banned, read("src/Disk/DiskRun.cs"))
        inv = read("src/Disk/DiskInventory.cs")
        code = "\n".join(l for l in inv.splitlines() if not l.strip().startswith("//"))
        self.assertNotIn("powershell.exe", code.lower())
        self.assertNotIn("Process.Start", inv)

    def test_phase8_hibernation_is_permission_based_and_safe(self):
        src = read("src/App/StoreEdition.cs")
        self.assertRegex(src, r"\[StoreFeature\.Hibernation\]\s*=\s*\(FeatureState\.NeedsPermission,\s*FeatureState\.NeedsPermission\)")
        hib = read("src/Power/Hibernation.cs")
        code = "\n".join(l for l in hib.splitlines() if not l.strip().startswith("//"))
        self.assertIn('"/hibernate on"', code)
        self.assertIn('"/hibernate off"', code)
        for banned in ("powershell", "Registry.SetValue", "SetValue(", "cmd.exe", "-EncodedCommand"):
            self.assertNotIn(banned, code)
        # Phase 15: the only elevated start goes through the one door (AdminGate), never Process.Start in this file
        self.assertNotIn("Process.Start", code)
        self.assertEqual(code.count("AdminGate.Start(AdminOp.HibernationSet, PowerCfg, Arguments(on))"), 1)
        self.assertIn("Arguments(on)", code)
        self.assertNotIn("Process.Start", read("src/Cleanup/CleanFinders.cs").split("class CleanHibernation")[1])

    def test_phase9_firewall_read_is_native_and_read_only(self):
        fw = read("src/Network/FirewallInfo.cs")
        code = "\n".join(l for l in fw.splitlines() if not l.strip().startswith("//"))
        self.assertIn("HNetCfg.FwPolicy2", code)
        for banned in ("netsh", "Process.Start", "powershell", "runas", ".Add(", "Rules.Remove", "FirewallEnabled ="):
            self.assertNotIn(banned if banned != ".Add(" else "Rules.Add(", code)
        self.assertNotIn("netsh", read("src/Network/NetDiag.cs"))

    def test_phase9_firewall_change_is_narrow_and_owned_only(self):
        src = read("src/Network/FirewallRun.cs")
        code = "\n".join(l for l in src.splitlines() if not l.strip().startswith("//"))
        self.assertNotIn("netsh", code)
        self.assertEqual(code.count("New-NetFirewallRule"), 1)
        self.assertEqual(code.count("Remove-NetFirewallRule"), 1)
        self.assertIn("-RemoteAddress LocalSubnet", code)
        self.assertIn("-Direction Inbound -Action Allow", code)
        for banned in ("-RemoteAddress Any", "-Profile Any", "Set-NetFirewallProfile", "Set-NetFirewallRule", "Disable-NetFirewall", "-Action Block"):
            self.assertNotIn(banned, code)
        self.assertIn("-ceq '", code)
        self.assertIn("AdminGate.Start(op, script)", code)   # Phase 15: through the one door
        self.assertIn("-EncodedCommand", read("src/Updates/ElevatedPs.cs"))
        # no other place starts the firewall tool or writes a firewall rule any more
        for path in ("src/App/MainWindow.xaml.cs", "src/Network/LinkChoiceUi.cs", "src/LinkShare/ShareLinkUi.cs", "src/Network/NetDiag.cs"):
            self.assertNotIn("netsh", read(path))
        # the Store edition no longer asks the person to restart Move It as administrator for the firewall
        self.assertNotIn("{ StoreFeature.FirewallRule }", read("src/App/StoreEdition.cs"))

    def test_migration_asks_no_extra_questions(self):
        src = read("src/App/MainWindow.xaml.cs")
        self.assertNotIn('Confirm("Choose individual files?"', src)
        self.assertNotIn('Confirm("Empty folders found"', src)

    def test_store_package_keeps_the_helper(self):
        self.assertIsNone(re.search(r"Content Remove=.*cloudflared", read("MoveIt.csproj")))


    def test_phase13_global_link_only_starts_the_pinned_bundled_tunnel(self):
        qt = read("src/Network/QuickTunnel.cs")
        code = "\n".join(l for l in qt.splitlines() if not l.strip().startswith("//"))
        gl = read("src/Network/GlobalLinkSupport.cs")
        # the file is checked right before it starts, and a failed check means no start
        self.assertIn("GlobalLinkSupport.Check(out var exe, force: true)", code)
        self.assertIn("GlobalLinkStatus.Ready", code)
        # nothing is downloaded and no other program is started
        for banned in ("HttpClient", "WebClient", "Invoke-WebRequest", "DownloadFile", "powershell", "cmd.exe"):
            self.assertNotIn(banned, code)
        self.assertIn("StartsWith(\"TUNNEL_\"", code)          # no tunnel token / certificate from the person's environment
        self.assertIn("(?!api\\.)", code)                       # cloudflared's own API address is never the share address
        self.assertIn("--no-autoupdate", code)
        self.assertIn("http://127.0.0.1:", code)                 # only the loopback share server is forwarded
        # fail closed: an unpinned file is refused in a release build; the pin is built into the assembly
        self.assertIn("GlobalLinkStatus.NotPinned", gl)
        self.assertIn("AssemblyMetadataAttribute", gl)
        proj = read("MoveIt.csproj")
        self.assertIn("CloudflaredSha256", proj)
        self.assertIn("CLOUDFLARED_WINDOWS_AMD64_SHA256", proj)
        # the screens give the real reason instead of a fixed sentence
        for path in ("src/LinkShare/ShareLinkUi.cs", "src/LinkShare/GlobalShareUi.cs", "src/LinkShare/ExplorerPanel.cs", "src/Transfer/WebReceiveUi.cs"):
            self.assertIn("QuickTunnel.UnavailableReason", read(path))
        st = read("src/App/StoreEdition.cs")
        self.assertRegex(st, r"\[StoreFeature\.GlobalLink\]\s*=\s*\(FeatureState\.Full,\s*FeatureState\.Full\)")

    def test_phase14_startup_and_store_self_update(self):
        st = read("src/App/StoreEdition.cs")
        self.assertRegex(st, r"\[StoreFeature\.StoreSelfUpdate\]\s*=\s*\(FeatureState\.Full,\s*FeatureState\.Full\)")
        su = read("src/Updates/StoreSelfUpdate.cs")
        code = "\n".join(l for l in su.splitlines() if not l.strip().startswith("//"))
        # the Store does the install, and only after the person pressed the button; no installer download, no process start
        self.assertIn("RequestDownloadAndInstallStorePackageUpdatesAsync", code)
        self.assertIn("GetAppAndOptionalStorePackageUpdatesAsync", code)
        for banned in ("HttpClient", "Process.Start", "powershell", "winget", "Registry"):
            self.assertNotIn(banned, code)
        self.assertIn("InitializeWithWindow", code)
        main = read("src/App/MainWindow.xaml.cs")
        self.assertIn("await StoreUpdateInstall()", main)
        self.assertIn('"Update", "Not now"', main)                  # the person confirms before the Store installs
        # background check: daily, notification only, never during a transfer, follows the existing switches
        auto = read("src/Updates/AutoUpdates.cs")
        tick = auto[auto.index("async Task StoreUpdateTick()"):auto.index('string autoLastSkip')]
        for needed in ("cfg.AutoNotify", "cfg.AutoPaused", "rxReceiving || Sending", "StoreSelfUpdate.Due", "NetworkAllowed", "ShouldNotify"):
            self.assertIn(needed, tick)
        self.assertNotIn("InstallAsync", tick)
        # startup: the Store task needs no registry write and a Store start is recognised without an argument
        sr = read("src/App/Startup.cs")
        store_part = sr[sr.index("#if STORE_BUILD"):sr.index("#else")]
        self.assertNotIn("Registry", store_part)
        self.assertIn("StartupTaskState.DisabledByUser", store_part)
        self.assertIn("ExtendedActivationKind.StartupTask", read("src/App/StartupActivation.cs"))
        self.assertIn("StartupActivation.Detect", read("src/App/App.xaml.cs"))
        self.assertNotIn('Contains("--startup")', read("src/App/App.xaml.cs"))
        # the manifest keeps the startup task off until the person turns it on
        self.assertRegex(read("store/Package.appxmanifest.template"), r'StartupTask TaskId="MoveItStartup" Enabled="false"')

    def test_phase11_android_app_source_is_honest_and_user_initiated(self):
        st = read("src/App/StoreEdition.cs")
        self.assertRegex(st, r"\[StoreFeature\.AndroidApp\]\s*=\s*\(FeatureState\.Full,\s*FeatureState\.Full\)")
        app = read("src/Transfer/AndroidApp.cs")
        code = "\n".join(l for l in app.splitlines() if not l.strip().startswith("//"))
        self.assertIn("apkFileNextToApp ? Source.LaptopFile", code)   # same rule in both editions
        for banned in ("adb", "Process.Start", "pm install", "Download", "HttpClient"):
            self.assertNotIn(banned, code)
        self.assertIn("Unknown sources", code)
        self.assertIn("(the phone needs internet)", code)
        pf = read("src/Transfer/PhoneFindApk.cs")
        self.assertIn("ShowPfApkPage", pf)
        self.assertNotIn("not inside this copy", pf)
        ui = read("src/Migration/AndroidUi.cs")
        self.assertIn("AndroidApp.ChoiceText", ui)
        self.assertNotIn("Get it with a QR code, no internet needed.", ui)
        self.assertNotIn("Remove=\"Companion\\*.apk\"", read("MoveIt.csproj"))   # the APK ships in the Store package too


    def test_phase12_backup_guard(self):
        g = read("src/Backup/BackupGuard.cs")
        eng = read("src/Backup/DriveBackupEngine.cs")
        self.assertEqual(eng.count("BackupGuard.IsOwnBackup("), 3)          # Measure, MeasureLive, Run
        self.assertIn("BackupGuard.SourceProblem(top.FullName, target)", eng)
        self.assertIn("BackupGuard.IsDiskFull(ex)", eng)
        self.assertIn("finished = !stop;", eng)                               # a stopped backup is never complete
        self.assertIn("BackupGuard.IsUnder(backupRoot, f)", read("src/Backup/Backup.cs"))
        self.assertIn("BackupGuard.Check()", read("src/App/SelfTestStore.cs"))
        code = "\n".join(l for l in g.splitlines() if not l.strip().startswith("//"))
        for banned in ("File.Delete", "Directory.Delete", "File.Move", "Process.Start"):
            self.assertNotIn(banned, code)                                    # the guard only answers questions
        for f in ("src/Backup", "src/Sync"):                                  # no edition branch: the tools work the same in the Store edition
            import pathlib as _p
            for p in (ROOT / f).glob("*.cs"):
                self.assertNotIn("STORE_BUILD", p.read_text(encoding="utf-8"))
                self.assertNotIn("StoreEdition.", p.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
