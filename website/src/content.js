// Content taken word for word from the existing docs/index.html (FAQ, privacy note, Samsung note). Edit here.
export const FAQ = [
 {
  "q": "What is MOVE IT?",
  "a": "<p>A file transfer app for Android and Windows. It moves files between an Android phone and a Windows laptop, and between two Android phones.</p>"
 },
 {
  "q": "Who made this?",
  "a": "<p>Aryan Gupta: a beginner who knows C, C++ and a little HTML, with a lot of help from ChatGPT and Claude. The full story is <a href=\"#story\">here</a>.</p>"
 },
 {
  "q": "Is it really built with AI?",
  "a": "<p>Yes. Most of the code came from asking ChatGPT and Claude for it, then fixing what broke. That is called vibe coding. Because of that, bugs are possible. If you find one, please report it on GitHub.</p>"
 },
 {
  "q": "Will it mess up my files?",
  "a": "<p>MOVE IT copies files. It does not delete or change the originals, and it does not overwrite files that already exist on the destination. Still, keep a backup of anything you cannot lose. That is good advice for every app, including this one.</p>"
 },
 {
  "q": "Can I send files from Android to Windows, and the other way?",
  "a": "<p>Yes. Phone to PC and PC to Phone are both in the app. Install MOVE IT on the laptop as well, and pair with the QR code.</p>"
 },
 {
  "q": "Can I transfer files between two Android phones?",
  "a": "<p>Yes. Both phones need MOVE IT and must be on the same Wi-Fi, or one phone joins the other's hotspot. On Android 10 or newer there is also Wi-Fi Direct (new): the receiving phone shows a QR code and the other phone joins it, with no shared network. If a phone does not support it, use Wi-Fi or a hotspot. You can send chosen files, or move photos, files, contacts, call history, calendar events and apps to a new phone.</p>"
 },
 {
  "q": "Does it need the internet?",
  "a": "<p>Only to download the app. Moving files needs no internet: the devices only have to share a Wi-Fi network, or be connected with a USB cable and USB tethering.</p>"
 },
 {
  "q": "Can I use a USB cable?",
  "a": "<p>Yes, with USB tethering between the phone and the laptop. The app shows the steps.</p>"
 },
 {
  "q": "Which Android versions work?",
  "a": "<p>Android 7.0 or newer.</p>"
 },
 {
  "q": "Do I need to register?",
  "a": "<p>No. There is no account and no sign-in.</p>"
 },
 {
  "q": "Chrome or Play Protect calls it a threat. Is it a virus?",
  "a": "<p>No. These warnings appear for every app installed from outside the Play Store, and for apps Google has not seen yet. MOVE IT also asks for access to photos and contacts, and scanners are cautious about that by design. Install it only from this page, and you can check the fingerprint below.</p>"
 },
 {
  "q": "What can the app see, and what does it never do?",
  "a": "<table class=\"perms\">\n<tr><td>Photos, videos, audio</td><td>To copy the files you choose.</td></tr>\n<tr><td>All files access</td><td>Only for moving everything to a new phone, so files keep their folders.</td></tr>\n<tr><td>Contacts, call history, calendar</td><td>Only when you pick them for a phone to phone move.</td></tr>\n<tr><td>Installed apps</td><td>Names, and the app files only when you move apps to a new phone.</td></tr>\n<tr><td>Text messages</td><td>Only for Save a copy of text messages and Put text messages back in Settings. Optional.</td></tr>\n<tr><td>Wi-Fi and wake lock</td><td>Keeps Wi-Fi fast and the phone awake during a transfer.</td></tr>\n</table>\n<p><span class=\"good\">Never:</span> passwords, sign-ins, Wi-Fi passwords or other apps' data. Text messages are only read when you tap Save a copy of text messages in Settings, and that copy is a file on your own phone. To put messages back, MOVE IT is the default SMS app only while it adds them, then you choose your normal SMS app again (picture messages are not restored). Nothing is sent until you start a transfer.</p>"
 },
 {
  "q": "How do I troubleshoot connection problems?",
  "a": "<p>Check that both devices are on the same Wi-Fi (or one is on the other's hotspot), and that the laptop's Windows Firewall allows MOVE IT. On the phone, keep the Ready to Receive screen open. If search finds nothing, use the QR code or type the address shown on the other device.</p>"
 },
 {
  "q": "How do I remove it?",
  "a": "<p>Long-press the MOVE IT icon and tap App info, then Uninstall. Files already copied stay where they are.</p>"
 },
 {
  "q": "Check that the file is genuine (SHA-256)",
  "a": "<p>Every build is made automatically by GitHub from the project's code. Fingerprint of the current file:</p><p><code data-sha>{{SHA}}</code></p><p>Compare it with an app such as Hash Droid. If it differs, do not install the file.</p>"
 }
];
export const PRIVACY_NOTE = "Phone to Phone, PC to Phone and laptop to laptop transfers are encrypted, and Phone to Phone and PC to Phone show a 4-digit code on both screens to compare. Phone to PC is encrypted too when the phone and the laptop both run the latest MOVE IT: the file contents and the list of what you send are protected. File names, the pairing code and progress texts still travel unprotected on your local network, so use your own home or hotspot network. If the laptop has an older MOVE IT, the app tells you that files go without encryption.";
export const SAMSUNG_NOTE = "If Auto Blocker stops the install, open Settings &rarr; Security and privacy &rarr; Auto Blocker and switch it off for now. The app is not on the Play Store, so Android asks these extra questions. That is normal.";
