# Security audit, v2.0.0 (Phase 4)

Done by reading the code. **Nothing was built or run on Windows**: only the source checks in `tools/test_security_hardening.py` ran.

| Area | Finding | Result |
|---|---|---|
| Pairing code guessing | `PairGuard`: 10 wrong tries per address in 5 minutes, then refused; used by the TCP receiver and the phone page. The nearby listener stops after 10 different wrong codes. | Already fine. |
| Pairing code strength | The code is part of the key (no PAKE). Someone who records one handshake can try the 6-digit codes offline. Changing this means a new wire format. | **Residual risk, not changed** (wire compatibility). |
| Secrets in memory | Shared secret, both keys and the text with the pairing code stayed in memory until garbage collection. | Wiped with `ZeroMemory` in `Secure.cs`. |
| Silent downgrade | Off by default (`AllowPlainFallback = false`); when on, the person is asked once per laptop and nothing is sent if there is no way to ask. The receiver refuses plain senders unless the setting is on. | Already fine. |
| Incoming names | `CleanSegment` + `Inside()` already stopped `..`, drive letters, `:` streams, trailing dots and spaces. It missed `CON.tar.gz` (reserved before the first dot), `COM¹`, `CONIN$`. | Fixed (`IsReservedName`). |
| Links in the save folder | A symbolic link or junction already inside the save folder would be followed. | Refused (`CrossesLink`; cloud placeholders are not links and still work). |
| `cloudflared.exe` | Started only when its SHA-256 equals the pin embedded at build time; hashed again right before start; missing, empty or wrong pin = not started (only a debug build may run an unpinned file). `TUNNEL_*` variables are removed. | Already fine. A file replaced in the few milliseconds between hash and start needs write access to the install folder (read-only in the Store package). |
| `AdminGate` | Fixed list of steps, script must contain its commands and none of the banned ones, programs only from System32 with fixed arguments, one step at a time, short audit log. | Already fine. |
| PowerShell quoting | `ElevatedPs.Q` doubled only `'`. PowerShell also ends a string at the curly quotes (U+2018, U+2019, U+201A, U+201B), so a name like `O’Neil` could break out. Two places quoted by hand. | `Q` fixed; both places now use it; a test forbids hand quoting. |
| Explorer menu (`MoveItMenu.cpp`) | Paths are quoted, a trailing backslash is doubled, a file name cannot contain `"`. If the DLL path could not be read it would have started a relative `MoveIt.exe`. | Fixed: it starts nothing then. |
| Phone page / web share | Replies had only `Cache-Control`. Listener binds all addresses on purpose (phone on the LAN or hotspot) and stops with `Stop()`. | Added `nosniff`, `no-referrer`, `X-Frame-Options: DENY`, `frame-ancestors 'none'`. **No script/style CSP yet**: the page uses inline script, so a full CSP needs a test on a phone. |
| Link share (`LinkShare.cs`) | Already has CSP, nosniff, no-referrer, no-frame, no-store, password lockout. | Already fine. |
| Privacy | "Report a problem" is empty-endpoint and sends only on Send, with a notice that it is public; only the exception type and Move It method names are taken. No pairing codes or keys are logged (checked by search). Icon lookups and the speed test run on a person's action (the icon lookups wait for winget consent in the Store edition). | Already fine. |

## Left for the maintainer
- Decide whether a PAKE (for example SPAKE2) is worth a new protocol version.
- Add a full Content-Security-Policy to the phone page after testing it on Android and iOS.
- Build the DLL and run the Explorer menu once (`shellext` was edited).
