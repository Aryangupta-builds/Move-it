"""Static checks for the QR code path (no Windows needed): the UI never blocks on a QR code, and the caches stay in place."""
import pathlib, re, unittest

SRC = pathlib.Path(__file__).resolve().parent.parent / "src"


class LogoQrTests(unittest.TestCase):
    def test_no_blocking_png_call_outside_logoqr(self):
        for p in SRC.rglob("*.cs"):
            if p.name == "LogoQr.cs":
                continue
            for n, line in enumerate(p.read_text(encoding="utf-8-sig").splitlines(), 1):
                self.assertNotRegex(line, r"LogoQr\.Png\(", f"{p.name}:{n} blocks on the QR code; use await LogoQr.PngAsync")

    def test_async_entry_and_caches(self):
        t = (SRC / "App" / "LogoQr.cs").read_text(encoding="utf-8-sig")
        self.assertIn("PngAsync(string text, int scale, CancellationToken ct = default)", t)
        self.assertIn("ECCLevel.H", t)
        self.assertIn("PngByteQRCode", t)   # plain fallback when the logo fails
        self.assertIn("ReadAllBytesAsync", t)   # logo file read once, no open handle
        self.assertNotIn("OpenRead", t)
        self.assertRegex(t, r"MaxPngs\s*=\s*\d+")


if __name__ == "__main__":
    unittest.main()
