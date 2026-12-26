"""Source checks: no install codes on screen, About names the edition. Run: python -m unittest tools/test_plain_words.py"""
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(p):
    return (ROOT / p).read_text(encoding="utf-8")


class PlainWords(unittest.TestCase):
    def test_no_winget_codes_in_notes(self):
        for p in ("src/Migration/AppsRestore.cs", "src/Migration/AndroidMigration.cs"):
            self.assertNotIn("winget code 0x", read(p))
            self.assertNotIn("exit code 0x", read(p))

    def test_about_is_the_same_in_every_edition(self):
        cs = read("src/App/MainWindow.xaml.cs")
        self.assertNotIn("Full version", cs)
        self.assertNotIn("AboutFullLink", cs + read("src/App/MainWindow.xaml"))
        self.assertNotIn("ShowFullVersionLink", read("src/App/StoreEdition.cs"))


if __name__ == "__main__":
    unittest.main()
