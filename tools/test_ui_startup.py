"""Source checks for UI smoothness and clean shutdown (no Windows needed)."""
import pathlib, re, unittest

SRC = pathlib.Path(__file__).resolve().parent.parent / "src"
# files that may block on a task: self-test (no window), a helper that wraps Task.Run, and the non-UI QR entry point
ALLOWED = {"App.xaml.cs", "Startup.cs", "LogoQr.cs"}
UI_DIRS = ["App", "Controls", "LinkShare", "Updates", "Cleanup", "Backup", "Power", "Search"]


class UiStartupTests(unittest.TestCase):
    def test_no_blocking_wait_in_ui_code(self):
        bad = []
        for d in UI_DIRS:
            for p in (SRC / d).rglob("*.cs"):
                if p.name in ALLOWED:
                    continue
                for n, line in enumerate(p.read_text(encoding="utf-8-sig").splitlines(), 1):
                    if re.search(r"\.GetAwaiter\(\)\.GetResult\(\)", line):
                        bad.append(f"{p.name}:{n}")
        self.assertEqual(bad, [], "sync-over-async in UI code: " + ", ".join(bad))

    def test_window_close_stops_everything(self):
        t = (SRC / "App" / "MainWindow.xaml.cs").read_text(encoding="utf-8-sig")
        i = t.index("Closed += (_, _) =>")
        block = t[i:i + 900]
        for needle in ("autoTimer?.Stop()", "autoCts?.Cancel()", "scheduleTimer?.Stop()", "rxPollTimer.Stop()", "Nearby.Stop()", "Lean.Cancel()", "StopAll(true)", "ShareStop()"):
            self.assertIn(needle, block, needle + " is missing from the Closed handler")

    def test_scheduler_start_does_not_touch_the_disk_on_the_ui_thread(self):
        t = (SRC / "Updates" / "AutoUpdates.cs").read_text(encoding="utf-8-sig")
        start = t[t.index("void StartAutoScheduler()"):t.index("static string WingetExe()")]
        self.assertIn("Task.Run(", start)
        self.assertLess(start.index("Task.Run("), start.index("File.Exists"))


if __name__ == "__main__":
    unittest.main()
