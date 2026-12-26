"""Source checks for the JSON source generation, the on-demand phone app and the ARM64 platform. Run: python -m unittest tools/test_json_sourcegen.py
No .NET SDK is needed: these catch a typo in a context name, a missing registration or a loosened rule before a Windows build does."""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent
SRC = ROOT / "src"
CTX = (SRC / "Core" / "AppJson.cs").read_text(encoding="utf-8")
PROJ = (ROOT / "MoveIt.csproj").read_text(encoding="utf-8")


def context_names(class_name):
    m = re.search(r"((?:\[Json[^\n]*\n)+)internal sealed partial class %s : JsonSerializerContext" % class_name, CTX)
    assert m, class_name
    return set(re.findall(r'TypeInfoPropertyName = "(\w+)"', m.group(1)))


class JsonSourceGen(unittest.TestCase):
    def test_every_context_member_used_exists(self):
        have = {c: context_names(c) for c in ("AppJson", "AppJsonIndented", "AppJsonCaseInsensitive")}
        used = 0
        for f in SRC.rglob("*.cs"):
            if f.name == "AppJson.cs":
                continue
            for ctx, name in re.findall(r"\b(AppJson(?:Indented|CaseInsensitive)?)\.Default\.(\w+)", f.read_text(encoding="utf-8")):
                used += 1
                self.assertIn(name, have[ctx], f"{f.name}: {ctx}.Default.{name} is not registered in AppJson.cs")
        self.assertGreater(used, 40)

    def test_every_registered_type_is_used_somewhere(self):
        text = "\n".join(f.read_text(encoding="utf-8") for f in SRC.rglob("*.cs") if f.name != "AppJson.cs")
        for ctx in ("AppJson", "AppJsonIndented", "AppJsonCaseInsensitive"):
            for name in context_names(ctx):
                self.assertRegex(text, r"\b%s\.Default\.%s\b" % (ctx, name), f"{ctx}.{name} is registered but never used")

    def test_no_reflection_json_left_for_named_types(self):
        # what is left must be an anonymous object (new { ... }) or a frame that is passed in as object
        for f in SRC.rglob("*.cs"):
            for i, line in enumerate(f.read_text(encoding="utf-8").splitlines(), 1):
                for m in re.finditer(r"JsonSerializer\.(Serialize|Deserialize|DeserializeAsync)(<\w[^>]*>)?\(", line):
                    if "AppJson" in line:
                        continue
                    ok = "new {" in line or "SerializeToUtf8Bytes" in line
                    self.assertTrue(ok, f"{f.name}:{i} reflection JSON on a named type: {line.strip()[:120]}")

    def test_private_types_in_the_context_are_internal_or_public(self):
        self.assertIn("internal sealed class Data", (SRC / "Migration" / "MigrationPrefs.cs").read_text(encoding="utf-8"))

    def test_trim_experiment_keeps_reflection_json_on(self):
        i = PROJ.index("$(TrimExperiment)' == 'true'")
        self.assertIn("<JsonSerializerIsReflectionEnabledByDefault>true</JsonSerializerIsReflectionEnabledByDefault>", PROJ[i:i + 600])


class OnDemandPhoneApp(unittest.TestCase):
    ODB = (SRC / "Network" / "OnDemandBinaries.cs").read_text(encoding="utf-8")

    def test_attribute_values_are_always_set(self):
        # AssemblyMetadataAttribute needs two arguments, so the value must come from a property that exists even when empty
        self.assertIn("<_Parameter2>$(CompanionApkShaBuilt)</_Parameter2>", PROJ)
        self.assertIn("<_Parameter2>$(CompanionApkUrlBuilt)</_Parameter2>", PROJ)

    def test_apk_is_dropped_only_with_a_valid_pin(self):
        self.assertIn("'$(CompanionApkOnDemand)' == 'true'", PROJ)
        self.assertIn("[0-9A-Fa-f]{64}", PROJ)
        self.assertIn('Content Remove="Companion\\MoveIt-Companion.apk"', PROJ)

    def test_download_is_hash_checked_and_url_restricted(self):
        self.assertIn("ApkUrlPrefix", self.ODB)
        self.assertIn("https://github.com/Aryangupta-builds/Move-it/releases/download/", self.ODB)
        self.assertIn("pinnedSha256", self.ODB)
        self.assertIn("File.Move(part, dest, true)", self.ODB)
        self.assertEqual(self.ODB.count("File.Move("), 1, "one place may keep a downloaded file, after the hash check")

    def test_fallback_is_the_official_page(self):
        self.assertIn("OnDemandBinaries.TryEnsureCompanionApkAsync", (SRC / "Migration" / "AndroidUi.cs").read_text(encoding="utf-8"))
        self.assertIn("OnDemandBinaries.TryEnsureCompanionApkAsync", (SRC / "Transfer" / "PhoneFindApk.cs").read_text(encoding="utf-8"))
        self.assertIn("OnDemandBinaries.CanDownloadApk", (SRC / "Network" / "WebShare.cs").read_text(encoding="utf-8"))


class Arm64(unittest.TestCase):
    def test_direct_build_can_target_arm64_and_store_stays_x64(self):
        self.assertIn("<Platforms>x64;ARM64</Platforms>", PROJ)
        self.assertIn("win-arm64", PROJ)
        self.assertIn('Name="NoStoreArm64Yet"', PROJ)
        # the default (CI passes -r win-x64 -p:Platform=x64 anyway) must still be x64
        self.assertIn("Condition=\"'$(Platform)' != 'ARM64'\">win-x64", PROJ)


if __name__ == "__main__":
    unittest.main()
