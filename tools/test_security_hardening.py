"""Source checks for the Phase 4 security rules (no Windows needed). They guard what must not be undone later."""
import pathlib, re, unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent
SRC = ROOT / "src"


def t(*p):
    return (SRC.joinpath(*p)).read_text(encoding="utf-8-sig")


class SecurityTests(unittest.TestCase):
    def test_powershell_quote_covers_curly_quotes_and_nobody_quotes_by_hand(self):
        q = t("Updates", "ElevatedPs.cs")
        for u in ("\\u2018", "\\u2019", "\\u201A", "\\u201B"):
            self.assertIn(u, q)
        for p in SRC.rglob("*.cs"):
            if p.name in ("ElevatedPs.cs", "SelfTestAdminGate.cs"):
                continue
            for n, line in enumerate(p.read_text(encoding="utf-8-sig").splitlines(), 1):
                self.assertNotRegex(line, r"Replace\(\"'\", \"''\"\)", f"{p.name}:{n} quotes for PowerShell by hand: use ElevatedPs.Q")

    def test_incoming_names_and_links(self):
        x = t("Transfer", "Transfer.cs")
        self.assertIn("IsReservedName", x)
        self.assertIn("CONIN$", x)
        self.assertIn("LinkTarget", x)
        self.assertGreaterEqual(x.count("CrossesLink(b, p)"), 2)   # Safe and SafeDir
        self.assertIn("Inside(b, p)", x)

    def test_handshake_secrets_are_wiped_and_downgrade_needs_a_yes(self):
        s = t("Network", "Secure.cs")
        self.assertGreaterEqual(s.count("CryptographicOperations.ZeroMemory"), 5)
        self.assertIn("FixedTimeEquals", t("Transfer", "Transfer.cs"))
        n = t("Transfer", "Transfer.cs")
        self.assertIn("public static bool AllowPlainFallback = false;", n)   # off by default
        self.assertIn("PlainWarning == null || !await PlainWarning(host)", n)   # asked once per laptop, no way to ask = nothing sent

    def test_pair_guard_and_cloudflared_fail_closed(self):
        g = t("Network", "PairGuard.cs")
        self.assertIn("const int Max = 10;", g)
        c = t("Network", "GlobalLinkSupport.cs")
        self.assertIn("catch { path = null; return GlobalLinkStatus.NotBundled; }", c)   # unreadable = not usable
        self.assertIn("force: true", t("Network", "QuickTunnel.cs"))   # hashed again right before start

    def test_web_share_replies_carry_security_headers(self):
        w = t("Network", "WebShare.cs")
        for h in ("X-Content-Type-Options: nosniff", "Referrer-Policy: no-referrer", "X-Frame-Options: DENY", "frame-ancestors 'none'"):
            self.assertIn(h, w)

    def test_shell_menu_never_uses_a_relative_exe(self):
        c = (ROOT / "shellext" / "MoveItMenu.cpp").read_text(encoding="utf-8-sig")
        self.assertIn("return L\"\";", c)
        self.assertIn("if (exe.empty()) return;", c)


if __name__ == "__main__":
    unittest.main()
