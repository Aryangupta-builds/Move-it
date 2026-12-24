"""Every dialog and drop-down uses the one shared style (src/App/MenuKit.cs)."""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent
OLD = re.compile(r"\bnew (ContentDialog|MenuFlyout)\b|\b(ContentDialog|MenuFlyout) \w+\([^)]*\) => new\(")


class UiStyleTest(unittest.TestCase):
    def test_no_plain_dialogs_or_menus(self):
        bad = []
        for f in (ROOT / "src").rglob("*.cs"):
            text = f.read_text(encoding="utf-8-sig")
            bad += [f"{f.name}: {m.group(0)}" for m in OLD.finditer(text)]
        self.assertEqual([], bad, "use MiDialog / MiMenu")


if __name__ == "__main__":
    unittest.main()
