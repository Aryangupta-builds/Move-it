import pathlib, re, unittest
ROOT = pathlib.Path(__file__).resolve().parent.parent
def src(p): return (ROOT / p).read_text(encoding="utf-8-sig")

class OneReaderForBothEditions(unittest.TestCase):
    def test_drivers_devices_disks_use_the_native_readers_everywhere(self):
        self.assertIn("=> DriverWuaNative.ScanAllAsync(ct)", src("src/Updates/Drivers.cs"))
        self.assertNotIn("IsStore", src("src/Updates/Drivers.cs"))
        d = src("src/Updates/DriverDevices.cs"); self.assertNotIn("IsStore", d); self.assertNotIn("ReadPowerShellAsync", d)
        self.assertIn("DiskNative.Enrich(lay)", src("src/Migration/MigrationPlacement.cs"))
        self.assertNotIn("IsStore", src("src/Migration/MigrationPlacement.cs"))
    def test_accessory_detection_is_native_and_not_edition_dependent(self):
        g = src("src/Updates/DriverSetup.cs"); ui = src("src/Updates/DriverUpdatesUi.cs")
        self.assertIn("GearFromInventory", g); self.assertNotIn("GearAsync", g); self.assertNotIn("GpusAsync", g)
        self.assertNotIn("IsStore", ui); self.assertIn("GearScan.GearFromInventory", ui)
    def test_no_powershell_left_in_the_read_paths(self):
        for p in ("src/Updates/DriverDevices.cs", "src/Updates/DriverSetup.cs", "src/Migration/MigrationPlacement.cs"):
            self.assertNotRegex(src(p), r'ProcessStartInfo\("powershell\.exe"', p)

class CiShipsThePhoneAppInBoth(unittest.TestCase):
    def test_store_job_does_not_refuse_the_apk(self):
        y = src(".github/workflows/build.yml")
        self.assertNotIn("not allowed in the Store edition", y); self.assertNotIn("ships no phone app", y)
        self.assertIn("publish-store/Companion/MoveIt-Companion.apk", y)

if __name__ == "__main__": unittest.main()
