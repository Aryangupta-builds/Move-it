"""Source checks for Phase 9. Run: python -m unittest tools/test_store_slim.py"""
import pathlib
import unittest

PROJ = (pathlib.Path(__file__).resolve().parent.parent / "MoveIt.csproj").read_text(encoding="utf-8")


class StoreSlim(unittest.TestCase):
    def test_slim_settings_without_trimming(self):
        self.assertIn("<PublishReadyToRun>true</PublishReadyToRun>", PROJ)
        # trimming exists only behind the opt-in TrimExperiment switch, never in a normal or Store build
        for line in PROJ.splitlines():
            if "<PublishTrimmed>true" in line:
                i = PROJ.splitlines().index(line)
                self.assertIn("TrimExperiment", "\n".join(PROJ.splitlines()[max(0, i - 2):i]))

    def test_store_is_framework_dependent_and_r2r_skips_sdk_projection(self):
        self.assertIn("<WindowsAppSDKSelfContained>false</WindowsAppSDKSelfContained>", PROJ)
        self.assertIn("StoreFrameworkDependent", PROJ)
        self.assertIn('PublishReadyToRunExclude Include="Microsoft.Windows.SDK.NET.dll"', PROJ)

    def test_no_single_file_and_cloudflared_only_bundled_in_store(self):
        self.assertNotIn("<PublishSingleFile>true", PROJ)
        self.assertIn('Exclude="Companion\\cloudflared.exe"', PROJ)
        self.assertIn("CloudflaredVersion", PROJ)


if __name__ == "__main__":
    unittest.main()
