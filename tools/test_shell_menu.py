"""Source checks for the Store right-click menu. Run: python -m unittest tools/test_shell_menu.py"""
import pathlib
import re
import unittest
import xml.dom.minidom

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(p):
    return (ROOT / p).read_text(encoding="utf-8")


class ShellMenu(unittest.TestCase):
    def test_manifest_and_dll_use_the_same_id(self):
        dlls = re.findall(r'uuid\("([0-9A-F-]{36})"\)', read("shellext/MoveItMenu.cpp"))
        self.assertEqual(len(dlls), 2)   # the "Share with MOVE IT" cascade and the top-level "Sync Selected Folders with MOVE IT"
        manifest = read("store/Package.appxmanifest.template")
        ids = re.findall(r'(?:Clsid|Class Id)="([0-9A-F-]{36})"', manifest)
        self.assertEqual(sorted(ids), sorted([dlls[0]] * 3 + [dlls[1]] * 2))   # two COM classes, three share verbs, two sync entries (class + Directory verb)
        xml.dom.minidom.parseString(manifest)

    def test_ci_builds_the_dll_first(self):
        y = read(".github/workflows/build.yml")
        self.assertLess(y.index("build_shellext.ps1"), y.index("Publish the Store edition"))


    # ---- Phase 10: Explorer integration --------------------------------------------------------------------------------------------------------------
    def test_phase10_manifest_has_share_target_for_files_only(self):
        m = read("store/Package.appxmanifest.template")
        self.assertIn('Category="windows.shareTarget"', m)
        self.assertIn("<uap:SupportsAnyFileType />", m)
        self.assertEqual(re.findall(r"<uap:DataFormat>(\w+)</uap:DataFormat>", m), ["StorageItems"])   # files and folders only: no text, no bitmaps
        self.assertNotIn("Registry", m)

    def test_phase10_dll_offers_its_commands_and_organize_only_for_one_folder(self):
        c = read("shellext/MoveItMenu.cpp")
        for title in ("Locally (same Wi-Fi)", "Globally (anywhere)", "Send to a device (laptop or phone)", "Organize this folder", "Sync Selected Folders with MOVE IT"):
            self.assertIn(title, c)
        self.assertIn("static const ULONG Count = 4;", c)
        self.assertIn("ECS_HIDDEN", c)
        self.assertIn("count != 1", c)
        self.assertIn("SFGAO_FOLDER", c)
        self.assertIn("SFGAO_STREAM", c)   # a .zip is a folder to Explorer but a file to the person
        code = "\n".join(l for l in c.splitlines() if not l.strip().startswith("//"))
        for banned in ("CreateFileW", "ShellExecute", "RegSetValue", "RegCreateKey", "WinHttp", "socket", "DeleteFile", "MoveFile", "system("):
            self.assertNotIn(banned, code)   # the DLL only starts MoveIt.exe; it reads, sends and changes nothing
        self.assertEqual(code.count("CreateProcessW"), 1)

    def test_phase10_switches_match_on_every_side(self):
        dll, app, shell = read("shellext/MoveItMenu.cpp"), read("src/App/App.xaml.cs"), read("src/App/ShellShare.cs")
        iss = read("installer/installer.iss")
        self.assertIn('--organize', dll)
        self.assertIn('OrganizeSwitch = "--organize"', shell)
        self.assertIn('--organize ""%1""', iss)
        self.assertIn('shell\\3SendToDevice\\command', iss)   # the direct menu has the same "Send to a device" entry as the Store menu
        self.assertIn('MoveIt.exe"" ""%1""', iss)
        self.assertIn("ShellShare.OrganizeSwitch", app)       # the early hand-off to a running Move It also covers it
        self.assertIn("QueueOrganize", shell)
        self.assertIn("organizeStart", read("src/Cleanup/FolderToolsUi.cs"))
        # "Send to a device" has no switch: plain paths are what Send to > Move It always used
        self.assertRegex(dll, r"default:\s*return q;")

    def test_phase10_organize_only_chooses_the_folder(self):
        ui = read("src/Cleanup/FolderToolsUi.cs")
        start = ui.index("organizeStart != null")
        around = ui[start:start + 400]
        self.assertIn("SetFolder(first)", around)
        for banned in ("FolderOrganizer.Apply", "Undo(", "UnsortAll", "Delete"):
            self.assertNotIn(banned, around)
        q = read("src/App/ShellShare.cs").split("public async void QueueOrganize")[1].split("public async void TellShareSkipped")[0]
        for banned in ("Apply(", "Directory.Delete", "File.Delete", "Move("):
            self.assertNotIn(banned, q)

    def test_phase10_share_intake_reads_paths_only_and_always_completes(self):
        src = read("src/App/ShareTargetIntake.cs")
        code = "\n".join(l for l in src.splitlines() if not l.strip().startswith("//"))
        self.assertIn("ExtendedActivationKind.ShareTarget", code)
        self.assertIn("StandardDataFormats.StorageItems", code)
        self.assertIn("ReportCompleted", code)
        self.assertIn("#if STORE_BUILD", code)   # the direct build is not packaged: no package calls there
        for banned in ("ReadAll", "OpenRead", "OpenStream", "CopyTo", "Process.Start", "Registry"):
            self.assertNotIn(banned, code)
        self.assertIn("File.Exists(p) || Directory.Exists(p)", code)   # only things that really exist on this PC

    def test_phase10_store_never_writes_explorer_registry_or_send_to(self):
        src = "\n".join(read(f"src/App/{f}") for f in ("ShareTargetIntake.cs", "ExplorerIntegration.cs", "ShellShare.cs"))
        for banned in ("SpecialFolder.SendTo", "usersendto", "shell:sendto", "Registry.", "CreateSubKey", "Classes\\", "AllFilesystemObjects", ".lnk"):
            self.assertNotIn(banned, "\n".join(l for l in src.splitlines() if not l.strip().startswith("//")))

    def test_phase10_gate_table(self):
        src = read("src/App/StoreEdition.cs")
        self.assertRegex(src, r"\[StoreFeature\.ExplorerShare\]\s*=\s*\(FeatureState\.Full,\s*FeatureState\.Full\)")
        self.assertRegex(src, r"\[StoreFeature\.ExplorerSend\]\s*=\s*\(FeatureState\.Full,\s*FeatureState\.Partial\)")
        self.assertRegex(src, r"\[StoreFeature\.ExplorerOrganize\]\s*=\s*\(FeatureState\.Full,\s*FeatureState\.Full\)")
        self.assertIn("Phase 10", read("docs/store/STORE_EDITION.md"))


if __name__ == "__main__":
    unittest.main()
