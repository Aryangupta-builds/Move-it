"""Source checks for upgrade Phase 2 (settings search catalog, Windows and Android).
The catalog may only describe REAL settings: every title must exist in the real screen source. Run: python -m unittest tools/test_settings_search.py"""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(p):
    return (ROOT / p).read_text(encoding="utf-8")


def windows_aliases():
    src = read("src/Search/SettingsCatalog.cs")
    return [(int(m.group(1)), m.group(2), m.group(3)) for m in re.finditer(r'new\((\d), "([^"]+)", "([^"]+)"', src)]


def android_aliases():
    src = read("android-companion/app/src/main/kotlin/com/moveit/companion/SettingsSearch.kt")
    block = src.split("val ALIASES", 1)[1].split("\n    )", 1)[0]
    return re.findall(r'"([^"]+)" to "([^"]+)"', block)


class WindowsCatalog(unittest.TestCase):
    def test_every_title_is_a_real_setting(self):
        xaml = read("src/App/MainWindow.xaml").replace("&amp;", "&")
        entries = windows_aliases()
        self.assertGreaterEqual(len(entries), 20)
        for _, title, _ in entries:
            self.assertTrue(f'"{title}"' in xaml or f">{title}<" in xaml, f"not a real setting in MainWindow.xaml: {title}")

    def test_section_numbers_and_unique_titles(self):
        entries = windows_aliases()
        self.assertEqual(len(entries), len({t.lower() for _, t, _ in entries}), "a title is listed twice")
        names = re.findall(r"SecGeneral|SecAppearance|SecConnection|SecTransfers|SecBackup|SecApps|SecSync|SecSystem|SecAbout",
                           read("src/App/SettingsNav.cs").split("StackPanel[] SettingsSections()", 1)[1].split("\n", 1)[0])
        for sec, title, _ in entries:
            self.assertTrue(0 <= sec < len(names), f"bad section for {title}")

    def test_catalog_is_wired_into_the_search(self):
        nav = read("src/App/SettingsNav.cs")
        self.assertIn("SettingsCatalog.WordsFor(e.Title)", nav)
        self.assertIn("SettingsCatalog.Suggestions()", nav)
        self.assertIn("new WrapRow()", nav)


class AndroidCatalog(unittest.TestCase):
    def test_every_alias_is_a_real_row(self):
        main = read("android-companion/app/src/main/kotlin/com/moveit/companion/MainActivity.kt")
        entries = android_aliases()
        self.assertGreaterEqual(len(entries), 10)
        for title, _ in entries:
            self.assertIn(f'"{title}"', main, f"not a real settings row in MainActivity.kt: {title}")

    def test_search_uses_the_ranking_and_keeps_real_rows_only(self):
        main = read("android-companion/app/src/main/kotlin/com/moveit/companion/MainActivity.kt")
        self.assertIn("SettingsSearch.rank(q, index, names)", main)
        self.assertIn("SettingsSearch.Entry(cat,", main)
        self.assertNotIn("it.third.contains(q, true)", main)

    def test_suggestions_are_not_dead_ends(self):
        src = read("android-companion/app/src/main/kotlin/com/moveit/companion/SettingsSearch.kt")
        main = read("android-companion/app/src/main/kotlin/com/moveit/companion/MainActivity.kt").lower()
        chips = re.search(r"SUGGESTIONS = listOf\(([^)]*)\)", src).group(1)
        for w in re.findall(r'"([^"]+)"', chips):
            self.assertIn(w[:6], main, f"suggestion finds nothing: {w}")


if __name__ == "__main__":
    unittest.main()
