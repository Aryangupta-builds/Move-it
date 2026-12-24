"""Go Global never opens the address form by itself: one plain sentence first, the form only behind Options... (Windows and Android)."""
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent
SENTENCE = "does not know yet how to reach"


class GoGlobalFlowTest(unittest.TestCase):
    def test_windows(self):
        text = (ROOT / "src/Chat/ChatModeUi.cs").read_text(encoding="utf-8-sig")
        self.assertIn(SENTENCE, text)
        self.assertNotIn("NeedsSetup && !await ChatGlobalSheet", text)

    def test_android(self):
        text = (ROOT / "android-companion/app/src/main/kotlin/com/moveit/companion/ChatModeUi.kt").read_text(encoding="utf-8-sig")
        self.assertIn(SENTENCE, text)
        self.assertNotIn('NeedsSetup) sheet(', text)


if __name__ == "__main__":
    unittest.main()
