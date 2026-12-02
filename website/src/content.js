// Page copy for the 11 sections (edit here) + FAQ text kept from the old site.
export const FAQ = [
 {
  "q": "What is MOVE IT?",
  "a": "<p>A file transfer app for Android and Windows. It moves files between an Android phone and a Windows laptop, and between two Android phones.</p>"
 },
 {
  "q": "Who made this?",
  "a": "<p>I did: Aryan Gupta, one person. I am a beginner who knows C, C++ and a little HTML, and I built MOVE IT with a lot of help from ChatGPT and Claude. The full story is <a href=\"#story\">here</a>.</p>"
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
  "q": "Can MOVE IT update my apps and drivers by itself?",
  "a": "<p>Yes, on Windows, and only if you turn it on. Automatic updates are off by default. You choose apps, drivers and junk cleaning separately, choose when it runs (when a fast network is connected, or at a fixed hour), and you can pause or stop it at any time. Apps come from winget's official source. Drivers come from Windows Update. A driver install needs administrator permission, so MOVE IT otherwise only tells you that a driver is available.</p><p>Automatic work only happens while MOVE IT is running. Turn on the tray option to keep it running in the background.</p>"
 },
 {
  "q": "What if my backup drive or a backup copy is damaged?",
  "a": "<p>Every file in a backup is stored with a fingerprint. Before a restore, MOVE IT checks every copy and shows you how many are good and how many are damaged. Damaged copies are skipped, never restored, and nothing is replaced until you press Restore.</p>"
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

export const GH = "https://github.com/Aryangupta-builds/Move-it";
export const ISSUES = GH + "/issues";

export const HERO = {
  pill: "Free. No cloud. No account.",
  title: "Move everything between any device.",
  lead: "Laptop to laptop, phone to laptop, phone to phone. Files, photos, contacts and apps travel straight from one device to the other, encrypted, over your own network.",
  req: { windows: "Windows 10 or newer", android: "Android 7.0 or newer" },
  small: "Made by one person. Improved with every update."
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
  we: "I was the person saying:",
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
    { n: "01", t: "The Idea", p: ["\u201cLet's build a one-click data migration application.\u201d", "Seemed simple enough."] },
    { n: "02", t: "The Learning Curve", p: ["I knew some C, some C++, and a little HTML.", "Apparently, I was about to learn a lot more."] },
    { n: "03", t: "Meet My AI Assistants", p: ["Claude and ChatGPT became important parts of my development journey.", "I brought the ideas. They helped me explore solutions, understand code, and work through problems."], logos: true },
    { n: "04", t: "The Debugging Era", p: ["It worked.", "Then it didn't.", "Then I changed something.", "Then something else stopped working.", "Classic development experience."] },
    { n: "05", t: "MOVE IT Takes Shape", p: ["One feature became another. Another became ten.", "And eventually, my little idea started looking like a real application."] }
  ]
};

export const INTRO = {
  label: "Okay, enough about me",
  title: "Meet MOVE IT.",
  lead: "A simpler way to move your data between devices, and to look after the laptop it lands on.",
  body: "Whether you're upgrading your laptop, moving files between computers, or moving a whole phone to a new one, MOVE IT is built to make it easier. Then it keeps going: it backs up, cleans up and keeps your apps and drivers up to date, when you ask it to.",
  keyLabel: "The basics",
  features: [
    ["Link", "Move Between Devices", "Windows laptops, Android phones and tablets, in any direction that makes sense."],
    ["Select", "Choose What Matters", "Pick single files, many files or whole folders instead of moving everything blindly."],
    ["Wifi", "Wireless or Cable", "Over your Wi-Fi, a hotspot, Wi-Fi Direct between phones, or a USB cable with tethering."],
    ["Gauge", "Know What's Happening", "Live progress, speed and a clear summary when it is done."],
    ["Lock", "Encrypted, Direct", "Device to device, with a short code to compare. No cloud in the middle."],
    ["Shield", "Never Overwritten", "Existing files are kept or backed up first. Nothing is replaced behind your back."]
  ]
};

// all features, grouped. c = accent colour name used in styles.css (--c-blue etc.)
export const GROUPS = [
  {
    id: "move", c: "blue", label: "Move", title: "Move Anything, Any Way.",
    lead: "Every direction, with or without a network, from one file to a whole phone.",
    items: [
      ["Laptop", "Laptop to laptop", "Windows to Windows", "Pair two laptops with a QR code and send files, folders or a full migration straight across your network."],
      ["Phone", "Android to laptop", "Android Phone or Tablet to Windows", "Send photos, videos, audio and files from the phone over Wi-Fi. Move contacts, your app list and a sign-in checklist in one guided run."],
      ["Usb", "USB cable", "Wireless or Cable", "No Wi-Fi? Connect the phone with a USB cable and USB tethering. The app shows each step."],
      ["Files", "Laptop to phone", "PC to Phone", "Send files from the laptop to your Android phone or tablet. The phone asks before it accepts anything."],
      ["Phone", "Phone to phone", "Phone to Phone, Even Without Wi-Fi", "Move photos, files, contacts, call history, calendar and apps to a new phone. Wi-Fi Direct works on Android 10 or newer. Even an iPhone can send files by scanning a QR code."],
      ["Apps", "Full migration", "Set Up a New Laptop in One Go", "Move your files, folders and the list of your apps. MOVE IT finds the official Windows versions and installs the ones you approve."],
      ["Resume", "Reliable", "Resume, Don't Restart", "If the connection drops, continue where it stopped. Verified files are not sent again."],
      ["Clock", "Schedule", "Scheduled Transfers", "Set a transfer for later and let it run while you get on with your day."]
    ]
  },
  {
    id: "safe", c: "green", label: "Keep safe", title: "Keep Your Files Safe.",
    lead: "Back up, sync and bring things back, with every copy checked.",
    items: [
      ["Sync", "Folder Sync", "Folder Sync", "Keep chosen folders matched across laptops, with a dashboard that shows what changed. Files that would be replaced are backed up first."],
      ["Drive", "Backup", "Back Up to an External Drive", "Plug in a USB drive and MOVE IT notices it. Scan first to see the size, then copy your important folders with live progress."],
      ["Refresh", "Restore", "Restore a Backup", "Pick a backup folder, see how many files are healthy, then bring them back with a progress bar. Damaged copies are skipped, never restored."],
      ["Sort", "Folders", "Auto-Organize Folders", "Sort messy folders by rules, and keep them sorted as new files arrive."]
    ]
  },
  {
    id: "care", c: "violet", label: "Look after your PC", title: "Keep Your Laptop Healthy.",
    lead: "The housekeeping you keep postponing, in one place. Every automatic job is off until you turn it on.",
    items: [
      ["Disk", "Storage", "Storage Manager", "A radar scan finds your biggest files, old files and biggest folders. You choose what goes to the Recycle Bin. Nothing is deleted for good."],
      ["Sparkle", "Cleanup", "Junk and Duplicate Cleaner", "Remove temporary files, caches and crash reports, or find duplicate copies. Your documents and photos are never touched. An optional weekly automatic clean uses the same safe list."],
      ["Refresh", "Apps", "Auto Updater for Apps", "Scan for outdated apps and update them from winget's official source, with each app's real icon and its old and new version."],
      ["Cpu", "Drivers", "Auto Updater for Drivers", "Find newer drivers for your hardware through Windows Update, make a restore point, and install with one permission prompt. Windows only."],
      ["Bell", "Automatic", "Automatic Mode", "Let MOVE IT update apps and drivers and clean junk by itself: when a fast, unmetered network is connected, or at a fixed hour. Notifications, a pause switch and a stop button are built in."],
      ["Pulse", "Self-check", "Self-Check", "Run a quick test of encryption, safe file writing and sync rules on your own laptop, with a clear pass or fail for each."]
    ]
  },
  {
    id: "private", c: "cyan", label: "Private by design", title: "Your Data Stays Yours.",
    lead: "No account, no upload, no one in the middle.",
    items: [
      ["Lock", "Encryption", "Encrypted Transfers", "Laptop to laptop, phone to phone and PC to phone are encrypted, with a 4-digit code on both screens to compare."],
      ["CloudOff", "No cloud", "No Cloud, No Account", "Files go straight from one of your devices to the other. There is nothing to sign up for and nothing to upload."],
      ["Shield", "Safe", "Never Overwritten", "Existing files are kept, or backed up first. Incoming files always wait for your Accept or Reject."]
    ]
  }
];

export const HOW = {
  label: "No rocket science required",
  title: "Three Steps. That's the Idea.",
  steps: [
    ["Link", "Connect Your Devices", "Open MOVE IT on both devices and pair them with a QR code."],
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

export const DL = {
  label: "Download",
  title: "Get MOVE IT.",
  lead: "Free, with no account. Install it on your laptop, then on your phone, and pair them with a QR code.",
  win: { t: "MOVE IT for Windows", p: "The installer for your laptop. Needs Windows 10 (version 1809) or newer.", btn: "Download for Windows" },
  and: { t: "MOVE IT for Android", p: "The companion app for your phone or tablet. Needs Android 7.0 or newer.", btn: "Download for Android" },
  note: "The Android app is not on the Play Store, so Android asks a few extra questions when you install it. That is normal. Download it only from this page.",
  small: "Made by one person, with curiosity. Improved with every update."
};

export const FOOT = {
  tag: "Your Data. Your Devices. Your Control.",
  last: "It started with one new laptop. It turned into something much bigger."
};
