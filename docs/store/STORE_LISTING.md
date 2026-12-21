# Microsoft Store listing (draft: edit freely, then paste into Partner Center)

Product name: Move It (final name confirmed by the owner; the Store must still accept the reservation).
Category: Utilities & tools. Price: free. Languages: English (add more only when the app UI is translated).

## Short description (under 100 characters)
Move files, folders and settings between PCs and phones on your own network.

## Long description
Move It moves your files between your own devices, without accounts and without the cloud. Pair two PCs, or a PC and a phone, on the same Wi-Fi or cable
and send what you choose. Messages and files are encrypted between your two devices. Nothing is uploaded to a Move It server, because there is none.

Three things it does well:
- Phone to phone and PC to PC moves: pick what to bring along (supported data), check it, move it.
- Phone to PC and PC to phone files: send photos, videos and folders in either direction, or share a link on your own network.
- Keep things tidy: clean junk files, find big and duplicate files, back up to a drive, keep two folders in sync.

Also: Local Chat between your paired devices, scheduled transfers, and a transfer history that stays on your device.

Privacy in one paragraph: no account, no ads, no analytics. Update checks are done by the Microsoft Store. The Store edition does not install other
programs, does not ask for administrator permission and does not open an internet tunnel. Full policy: <PRIVACY_POLICY_URL> (the page `website/privacy.html` once the site is live).

Not in the Store edition (available in the direct download from <WEBSITE_URL>): driver and app updaters, the internet "Share globally" link, the Explorer
right-click menu, and the optional uninstall feedback form.

## Feature list (bullets for the listing)
- Send files and folders between PCs and phones on your network
- Move data to a new PC or phone (supported data only)
- Private Local Chat between your paired devices
- Clean junk, find duplicates and large files, storage manager
- Back up to an external drive, restore, folder sync, scheduled transfers
- Share a link on your own network, no account needed

## Links (fill in; use real values only in Partner Center, not in this repo)
- Support URL: <SUPPORT_URL> (for example the GitHub issues page of the project)
- Privacy policy URL: <PRIVACY_POLICY_URL>
- Website: <WEBSITE_URL>
- Support contact e-mail: <SUPPORT_EMAIL> (use the contact address already in the public privacy policy; not copied here)

## Data-collection disclosure (matches `website/privacy.html`)
| Question | Answer for the Store edition |
|---|---|
| Does the app collect personal data? | No. No account, no analytics, no ads, no crash upload |
| Does the app send data to the developer? | No. The optional uninstall-feedback form is part of the direct installer's uninstaller; the Store edition has no such form and sends nothing |
| Direct build only: what the uninstall feedback sends (opt-in, one time) | Reasons ticked, star rating, optional comment (up to 500 characters), a random number made at that moment, Move It version, Windows version. No name, e-mail address or file names. It goes to a private spreadsheet owned by the developer |
| Network use | Talks to the other device on the local network. Optional Global Chat through a router port-forward or a relay the person runs (off by default, time-boxed). No Move It server stores files |
| Encryption | End-to-end between the two devices; not independently audited (say so; do not claim "audited") |
| Data that stays on the device | Transfer history, settings, pairing keys and chat vault, under the app's data folder; removed on uninstall |
| Children | Not directed at children; collects no personal data from anyone |

## Age rating notes (IARC questionnaire answers to give)
No violence, no sexual content, no gambling, no user-to-user public content (chat is private between the person's own paired devices, files and messages are
not moderated by the developer), no purchases, no location sharing, no web browsing inside the app. Expected rating: 3+/Everyone. Answer the
"users can interact / share" question honestly: yes, between devices the person pairs, privately.

## Notes for certification (paste into "Notes for certification")
The app is a desktop (full-trust) WinUI 3 program. `runFullTrust` is needed to read and write the folders the person chooses. `privateNetworkClientServer`
is needed to talk to the person's other devices on the local network (ports 50507 and 50621 and a local web share). `internetClient` is needed for the optional,
off-by-default Global Chat relay. The Store edition never requests administrator permission, never downloads or starts other programs and does not edit the registry.
A StartupTask is offered but disabled until the person switches it on in the app.

## Screenshots (REAL ones are still to be made: not faked here)
Required sizes: 1366x768 and 1920x1080 (PNG). Use demo data only: invented device names ("Demo PC", "Demo Phone"), invented files (`Holiday.jpg`), no real names,
paths or IDs. Shot list: 1 home with the three flows, 2 phone to PC send, 3 PC to PC move, 4 Local Chat, 5 cleanup result, 6 backup / folder sync.
Take them from the Store edition so that the left-out tools show their "Not in the Store edition" wording. Save to `docs/store/screenshots/` and list them here.
