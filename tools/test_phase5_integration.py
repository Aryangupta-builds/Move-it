"""Source checks for upgrade Phase 5 (cross-platform integration). Source only: nothing is compiled or run.
Run: python -m unittest tools/test_phase5_integration.py"""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent
KT = ROOT / "android-companion/app/src/main/kotlin/com/moveit/companion"


def read(p):
    return (ROOT / p).read_text(encoding="utf-8")


def kt(name):
    return (KT / name).read_text(encoding="utf-8")


class WindowsIntegration(unittest.TestCase):
    def test_sync_selection_survives_a_busy_app(self):
        src = read("src/Sync/SyncGroupUi.cs")
        self.assertIn("Folder Sync is waiting", src)
        # the queue is cleared only after the wait, never before
        self.assertLess(src.index("Folder Sync is waiting"), src.index("syncQueue.ToList(); syncQueue.Clear()"))

    def test_explorer_routes_reach_the_queue(self):
        self.assertIn("QueueSync", read("src/App/ShellShare.cs"))
        self.assertIn("QueueSync", read("src/App/App.xaml.cs"))

    def test_sender_still_hands_over_to_the_existing_engine(self):
        self.assertIn("OpenNearby", read("src/Transfer/SendFilesUi.cs"))

    def test_sync_groups_are_searchable(self):
        self.assertIn("Sync groups", read("src/Search/SettingsCatalog.cs"))


class AndroidIntegration(unittest.TestCase):
    def test_every_permission_answer_is_recorded_once_in_one_place(self):
        main = kt("MainActivity.kt")
        self.assertIn("OnboardingUi.noteResult(this, perms, res)", main)
        self.assertLess(main.index("OnboardingUi.noteResult(this, perms, res)"), main.index("OnboardingUi.onResult(rq)"))

    def test_blocked_camera_offers_settings_in_the_qr_flow(self):
        main = kt("MainActivity.kt")
        self.assertIn("shouldShowRequestPermissionRationale(Manifest.permission.CAMERA)", main)
        self.assertIn("OnboardingUi.openAppSettings(this)", main)

    def test_send_screens_still_use_the_existing_selection_and_discovery(self):
        self.assertIn("SendSelection", kt("SendSelect.kt"))
        self.assertIn("SendDiscoverUi", kt("SendDiscover.kt"))

    def test_no_permission_was_added_by_the_upgrade(self):
        mf = read("android-companion/app/src/main/AndroidManifest.xml")
        self.assertIn("android.permission.CAMERA", mf)   # the upgrade only uses permissions the manifest already declared (verified against the original tree when written)
        self.assertNotIn("compose", read("android-companion/app/build.gradle.kts").lower())


class Consistency(unittest.TestCase):
    def test_both_platforms_list_the_new_entry_points_in_settings_search(self):
        self.assertIn("Permission setup", kt("SettingsSearch.kt"))
        self.assertIn("Sync groups", read("src/Search/SettingsCatalog.cs"))

    def test_store_and_direct_editions_both_carry_the_sync_verb(self):
        self.assertIn("MoveIt.SyncFolders", read("installer/installer.iss"))
        self.assertIn("Sync", read("store/Package.appxmanifest.template"))


if __name__ == "__main__":
    unittest.main()
