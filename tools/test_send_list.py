"""Source checks for Phase 7 (send list clears after a finished transfer). Run: python -m unittest tools/test_send_list.py"""
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(p):
    return (ROOT / p).read_text(encoding="utf-8")


class SendList(unittest.TestCase):
    def test_every_send_path_trims_the_list(self):
        self.assertIn("TrimSendList(snapshot", read("src/App/MainWindow.xaml.cs"))
        self.assertIn("TrimSendList(q.Items", read("src/Transfer/QueueUi.cs"))
        self.assertIn("toSend.Clear()", read("src/Transfer/PhoneSend.cs"))

    def test_android_keeps_the_list_when_files_failed(self):
        src = read("android-companion/app/src/main/kotlin/com/moveit/companion/P2pScreen.kt")
        self.assertIn("!full && res.failed == 0", src)
        self.assertIn("if (failed == 0) picked.clear()", src)


if __name__ == "__main__":
    unittest.main()
