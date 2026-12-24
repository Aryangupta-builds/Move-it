"""Settings > About has ONE "Report a problem" button; the GitHub page button has a different name."""
import pathlib
import unittest

XAML = pathlib.Path(__file__).resolve().parent.parent / "src/App/MainWindow.xaml"


class ReportButtonsTest(unittest.TestCase):
    def test_one_report_button(self):
        text = XAML.read_text(encoding="utf-8-sig")
        self.assertEqual(1, text.count('Content="Report a problem"'))
        self.assertIn('Content="Open on GitHub" Click="Issues_Click"', text)


if __name__ == "__main__":
    unittest.main()
