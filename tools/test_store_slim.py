"""Source checks for Phase 9. Run: python -m unittest tools/test_store_slim.py"""
import pathlib
import unittest

PROJ = (pathlib.Path(__file__).resolve().parent.parent / "MoveIt.csproj").read_text(encoding="utf-8")


class StoreSlim(unittest.TestCase):
    def test_slim_settings_without_trimming(self):
        self.assertIn("<PublishReadyToRun>true</PublishReadyToRun>", PROJ)
        self.assertNotIn("<PublishTrimmed>true", PROJ)


if __name__ == "__main__":
    unittest.main()
