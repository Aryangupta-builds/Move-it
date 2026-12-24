"""Android dialogs all use the one shared card look (ChatSheet), never the plain system AlertDialog."""
import pathlib
import unittest

KT = pathlib.Path(__file__).resolve().parent.parent / "android-companion/app/src/main/kotlin/com/moveit/companion"


class AndroidDialogStyleTest(unittest.TestCase):
    def test_no_plain_system_dialogs_or_popups(self):
        bad = []
        for f in KT.glob("*.kt"):
            text = f.read_text(encoding="utf-8-sig")
            for word in ("AlertDialog", "PopupMenu(", "Spinner("):
                if word in text and f.name != "ChatSheet.kt":
                    bad.append(f"{f.name}: {word}")
        self.assertEqual([], bad)

    def test_one_corner_radius(self):
        for name in ("MainActivity.kt", "P2pScreen.kt", "ChatSheet.kt"):
            text = (KT / name).read_text(encoding="utf-8-sig")
            self.assertIn("RADIUS_DP", text, name)


if __name__ == "__main__":
    unittest.main()
