# MSIX runtime verification (manual, on a real Windows 10/11 PC)

Nothing in this list has been run yet. Fill the "Result" column from a real machine; do not copy results from the direct build.
Install the package from CI (artifact `MoveIt-Store-Edition`) using a signed test package, or from Partner Center's flight/test submission.

| # | Check | Expected | Result |
|---|---|---|---|
| 1 | Data folder: send and receive a file, restart, history is still there | Data lives under the package's virtualised `%LocalAppData%`; vault and settings survive restart and package update | not run |
| 2 | Local Chat: pair a phone, send text and a file | Works; vault is created in the package's data folder and not readable by other apps | not run |
| 3 | Tray icon | Appears, menu works, closing the window keeps the tray | not run |
| 4 | Start with Windows: switch on in Settings, sign out and in | Starts hidden in the tray (`--startup`); Task Manager > Startup shows Move It; switching off removes it | not run |
| 5 | Listening ports 50507, 50621 and the web share port | A phone on the same Wi-Fi connects; Windows firewall prompt appears once for private networks | not run |
| 6 | Loopback `HttpListener` (local share link, Web Chat) | Works. If it is blocked by loopback isolation, the cause and fix are written here | not run |
| 7 | UPnP port mapping | Works or fails with the normal friendly message | not run |
| 8 | Device discovery on the LAN | The other PC and the phone are found | not run |
| 9 | Explorer right-click menu | "Share with MOVE IT" with Locally, Globally, Send to a device, and Organize this folder (one folder only) | not run |
| 10 | Left-out tools | Driver install and automatic updates are not offered; winget runs only after the person agrees; cloudflared only after "Share globally"; administrator steps only after a preview | not run |
| 11 | Updates tab / "Check for updates" | Says the Microsoft Store updates Move It; no network request to GitHub | not run |
| 12 | Upgrade from an older MSIX | Settings, history, pairing and vault are kept | not run |
| 13 | Uninstall | Package data is removed; nothing is left behind in the registry or start-up | not run |
| 14 | `StartupReg` first run | `StartupTask` state is read without an exception on a clean install | not run |

Known risks to look at first: (a) `StartupTask` calls from a desktop WinUI app, (b) the loopback listener under package isolation,
(c) `Process.GetProcessesByName`/file access to folders outside the package (these need `runFullTrust`, which is declared).
