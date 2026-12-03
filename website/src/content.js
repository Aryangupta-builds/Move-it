// Page copy for the 11 sections (edit here) + FAQ text kept from the old site.
export const FAQ = [
 {
  "q": "What is MOVE IT?",
  "a": "<p>A moving-to-a-new-laptop companion for Windows and Android. It moves everything from your old laptop to the new one, moves files between a phone and a laptop, and between two Android phones. It also helps with the chores after the move, like updating software and organizing folders.</p>"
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
  "q": "Is there an iPhone version?",
  "a": "<p>No. Apple wants $99 a year and a Mac before my app may even say hello. I have a laptop, a phone and vibes. If the vibes ever get funded, I will reconsider.</p><p>In the meantime an iPhone can still send files to a laptop that runs MOVE IT: scan the QR code with the camera.</p>"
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

export const GH = "https://github.com/Aryangupta-builds/Move-it";
export const ISSUES = GH + "/issues";

export const HERO = {
  label: "Windows. Android. Direct.",
  pill: "Windows \u00b7 Android \u00b7 No cloud",
  req: { windows: "Windows 10 or 11", android: "Android 7 or newer" },
  title: "Move Everything. Between Any Devices.",
  lead: "Phone to laptop, laptop to laptop, phone to phone. Your files, photos, contacts and even your app list, carried across in one go.",
  body: "Every transfer is encrypted and goes straight from one device to the other over your own network. No cloud, no account.",
  small: "No cloud. No complicated setup. Just your data, moving where it belongs."
};

export const STORY = {
  label: "How it all started",
  title: "I Just Wanted a New Laptop.",
  punch: "That's literally it.",
  intro: "I was getting a new laptop and wanted to move everything from the old one.",
  things: ["Files", "Folders", "Photos", "Videos", "Documents", "Everything"],
  think: "I thought it would be simple.",
  plan: ["Find an app.", "Connect two laptops.", "Click Transfer.", "Done."],
  but: "Except finding the right solution wasn't as easy as I expected.",
  end: "Apparently, moving to a new laptop was going to be an adventure."
};

export const PROBLEM = {
  label: "A very simple problem",
  title: "Why Is Moving Data Such a Big Deal?",
  nots: ["I didn't want complicated migration tools.", "I didn't want unnecessary cloud uploads.", "I didn't want to spend hours figuring out what goes where."],
  want: "I just wanted one simple thing:",
  quote: "Select what I need. Transfer it. Get on with life.",
  how: "How hard could that be?",
  end: "Well... that question started everything."
};

export const PLANB = {
  label: "Plan B",
  title: "So I Decided to Build It Myself.",
  lead: "Because apparently, building an application sounded easier than finding one.",
  a: "I had the idea. I had the motivation.",
  b: "There was just one tiny problem.",
  c: "I wasn't exactly a professional software developer."
};

export const VIBE = {
  label: "A moment of honesty",
  title: "I Used to Make Fun of Vibe Coders.",
  yes: "Yes. Seriously.",
  me: "I was the person saying:",
  said: ["\u201cReal developers write code.\u201d", "\u201cYou can't just ask AI to build an application.\u201d", "\u201cVibe coding? Come on!\u201d"],
  then: "And then I decided to build an entire application.",
  flex: "Suddenly, my opinions became... flexible.",
  before: "\u201cAI can't build real software.\u201d",
  after: "\u201cClaude, ChatGPT... I have a small problem.\u201d",
  end: "Actually, it wasn't small."
};

export const JOURNEY = {
  label: "Building in public (sort of)",
  title: "From a Simple Idea to a Lot of Debugging.",
  steps: [
    { n: "01", t: "The Idea", p: ["\u201cI'm going to build a one-click data migration application.\u201d", "Seemed simple enough."] },
    { n: "02", t: "The Learning Curve", p: ["I knew some C, some C++, and a little HTML.", "Apparently, I was about to learn a lot more."] },
    { n: "03", t: "Meet My AI Assistants", p: ["Claude and ChatGPT became important parts of my development journey.", "I brought the ideas. They helped me explore solutions, understand code, and work through problems."], logos: true },
    { n: "04", t: "The Debugging Era", p: ["It worked.", "Then it didn't.", "Then I changed something.", "Then something else stopped working.", "Classic development experience."] },
    { n: "05", t: "MOVE IT Takes Shape", p: ["One feature became another. Another became ten.", "And eventually, my little idea started looking like a real application."] }
  ]
};

export const INTRO = {
  label: "Okay, enough about me",
  title: "Meet MOVE IT.",
  lead: "A simpler way to move your data between devices.",
  body: "Whether you're upgrading your laptop, moving files between computers, or transferring data between supported phones and PCs, MOVE IT is built to make the process easier, and to take care of the boring chores that come after it.",
  keyLabel: "Key features",
  features: [
    ["Link", "Move Between Devices", "Transfer data between supported Windows computers, Android phones, and tablets."],
    ["Select", "Choose What Matters", "Select individual files, multiple files, or folders instead of transferring everything blindly."],
    ["Wifi", "Local Transfers", "Move data over supported local network connections without relying on cloud storage."],
    ["Usb", "Wireless or Wired", "Use supported wireless connections or USB tethering where available."],
    ["Gauge", "Know What's Happening", "See transfer progress and useful information while your data moves."],
    ["Lock", "Your Data Stays Yours", "MOVE IT is designed around direct device-to-device transfers rather than requiring a cloud account."]
  ]
};

export const MORE = {
  label: "Beyond file sharing",
  title: "Not Just Another File Sender.",
  lead: "Most tools stop the moment a file lands. MOVE IT moves your whole phone, installs what you need, then keeps going: it helps you clean up, sort out and keep everything in sync.",
  items: [
    ["Phone", "Android to Windows", "Your Whole Android, on Your Laptop", "Photos, videos, audio, contacts, your app list and a sign-in checklist move to a Windows laptop in one guided run. No cloud, no cable fuss."],
    ["Apps", "Apps", "Windows Apps, Installed for You", "MOVE IT checks the apps on your phone, finds their official Windows versions (winget and Microsoft Store) and installs the ones you approve."],
    ["Refresh", "Updates", "App Updates in One Place", "See which apps on your laptop have a newer version and update them from the official source, one confirmation at a time."],
    ["Disk", "Storage", "Storage Manager", "See where your space actually went, by category, and clear it up without guessing."],
    ["Sparkle", "Cleanup", "Junk and Duplicate Cleaner", "Scan for junk files and duplicate copies, then remove only what you choose."],
    ["Sort", "Folders", "Auto-Organize Folders", "Sort messy folders by rules, and keep them sorted in the background as new files arrive."],
    ["Sync", "Sync", "Folder Sync", "Keep chosen folders matched across devices, with a dashboard that shows what changed."],
    ["Drive", "Backup", "Back Up to an External Drive", "Copy what matters to a drive you own, with progress you can follow."],
    ["Clock", "Schedule", "Scheduled Transfers", "Set a transfer for later and let it run while you get on with your day."],
    ["Resume", "Reliable", "Resume, Don't Restart", "If the connection drops, continue where it stopped. Files already verified are not sent again."],
    ["Shield", "Safe", "Encrypted, Never Overwritten", "Transfers are encrypted and checked with a pairing code. Existing files are kept, or backed up first."],
    ["Phone", "Phones", "Phone to Phone Migration", "Move photos, files, contacts, call history and calendar to a new phone. Even an iPhone can send files by scanning a QR code."]
  ]
};

export const HOW = {
  label: "No rocket science required",
  title: "Three Steps. That's the Idea.",
  steps: [
    ["Link", "Connect Your Devices", "Open MOVE IT on your devices and establish a connection."],
    ["Select", "Select Your Data", "Choose the files, folders, and supported data you actually want to move."],
    ["Play", "Transfer and Enjoy", "Start the transfer and follow its progress."]
  ],
  end: "That's it. No unnecessary drama."
};

export const REALITY = {
  label: "A little reality check",
  title: "No, I Didn't Build It With Magic.",
  body: "Just curiosity, late-night ideas, AI-assisted coding, debugging, learning, and a questionable number of \u201cWhy isn't this working?\u201d moments.",
  a: "I am still learning. I am still improving.",
  b: "And MOVE IT is growing with me."
};

export const CTA = {
  label: "Your turn",
  title: "It Started With a Laptop. Now It Moves Anything.",
  body: "Old laptop to new laptop was only the beginning. Phone to laptop, laptop to phone, phone to phone, or to anyone with a link. Pick what you want to move, and MOVE IT carries it across.",
  small: "Free. No account. Built by one person, improved with every update.",
  routesTitle: "Every direction",
  // [from icon, to icon, title, caption]
  routes: [
    ["Laptop", "Laptop", "Laptop to laptop", "Your whole old laptop, onto the new one."],
    ["Phone", "Laptop", "Phone to laptop", "Photos, videos, contacts and your app list."],
    ["Laptop", "Phone", "Laptop to phone", "Send files the other way, just as easily."],
    ["Phone", "Phone", "Phone to phone", "Move to a new phone, even without shared Wi-Fi."],
    ["Qr", "Laptop", "iPhone to laptop", "Scan a QR code with the camera. No app needed."],
    ["Phone", "Globe", "Share by link", "Anyone opens it in a browser and downloads."]
  ],
  movesTitle: "What it moves",
  moves: ["Files", "Folders", "Photos", "Videos", "Music", "Documents", "Contacts", "Call history", "Calendar", "Text messages", "Apps", "A whole phone"],
  trust: [
    ["Gift", "Free, no account"],
    ["CloudOff", "No cloud in between"],
    ["Lock", "Encrypted, 4-digit check"],
    ["Usb", "Wi-Fi, hotspot or USB"]
  ],
  req: "Windows 10 or 11 \u00b7 Android 7 or newer"
};

// 2.3 iOS: one line next to the download buttons, one FAQ answer
export const IOS = {
  note: "No iPhone app. Apple wants $99 a year and a Mac just to say hello. I have a laptop, a phone and vibes."
};

export const FOOT = {
  tag: "Your Data. Your Devices. Your Control.",
  last: "Started with a new laptop. Turned into something much bigger."
};

export const GROWTH = {
  label: "Then I got a little greedy",
  title: "While I Was At It, I Fixed the Annoying Parts Too.",
  lead: "I was vibe coding anyway. So every irritating chore that comes right after a new laptop got added to the same app.",
  steps: [
    ["Link", "Move", "Move Everything First", "Old laptop to new laptop: files, folders, photos, all of it. This is where it started."],
    ["Refresh", "Software", "Update the Software", "Your apps arrive, but not always in their latest version. See which ones have a newer official version and update them from one place."],
    ["Bolt", "Drivers", "Update the Drivers", "A fresh laptop wants fresh drivers too. MOVE IT asks Windows Update what is newer for this laptop, you tick what you want, and it can make a restore point first. Windows asks once for administrator permission, and some drivers need a restart."],
    ["Sort", "Folders", "Organize the Folders", "Desktop and Downloads arrive messy. Sort them by rules, and keep them sorted as new files come in."]
  ],
  punch: "So MOVE IT is not just a file sender.",
  end: "It is the whole new-laptop checklist, in one app."
};
