"""Source checks for Store certification. Run: python -m unittest discover -s tools -p "test_*.py" """
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(p):
    return (ROOT / p).read_text(encoding="utf-8")


class StoreCompliance(unittest.TestCase):
    def test_every_winget_start_is_guarded(self):
        for p in ("src/Migration/AppsRestore.cs", "src/Migration/AndroidMigration.cs", "src/Migration/AppSourceUi.cs",
                  "src/Migration/BulkInstall.cs", "src/Updates/AppUpdatesUi.cs", "src/Transfer/Transfer.cs"):
            self.assertIn("StoreEdition.MayRunWinget", read(p), p)

    def test_migration_asks_before_export(self):
        self.assertIn("if (apps) await WingetConsent();", read("src/App/MainWindow.xaml.cs"))

    def test_manifest_images_are_small_enough(self):
        for f in (ROOT / "StoreAssets").glob("*.png"):
            self.assertLessEqual(f.stat().st_size, 204800, f.name)


if __name__ == "__main__":
    unittest.main()
