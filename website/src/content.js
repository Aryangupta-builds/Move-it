// Page copy for the 7-section site (edit here): 1 Hero, 2 Story, 3 Features, 4 How it works, 5 FAQ, 6 Final download, 7 Footer.
export const GH = "https://github.com/Aryangupta-builds/Move-it";
export const ISSUES = GH + "/issues";
export const EMAIL = "moveitwindows@gmail.com";

export const PRIVACY_NOTE = "Phone to Phone, PC to Phone and laptop to laptop transfers are encrypted, and Phone to Phone and PC to Phone show a 4-digit code on both screens to compare. Phone to PC is encrypted too when the phone and the laptop both run the latest Move It: the file contents and the list of what you send are protected. File names, the pairing code and progress texts still travel unprotected on your local network, so use your own home or hotspot network. If the laptop has an older Move It, the app tells you that files go without encryption.";
export const SAMSUNG_NOTE = "If Auto Blocker stops the install, open Settings &rarr; Security and privacy &rarr; Auto Blocker and switch it off for now. The app is not on the Play Store, so Android asks these extra questions. That is normal.";

// 1. HERO
export const HERO = {
  pill: "Windows \u00b7 Android \u00b7 No cloud",
  req: { windows: "Windows 10 or 11", android: "Android 7 or newer" },
  lead: "Phone to laptop, laptop to laptop, phone to phone. Encrypted, direct over your own network. No cloud, no account."
};
export const IOS = {
  note: "No iPhone app. Apple wants $99 a year and a Mac just to say hello. I have a laptop, a phone and vibes."
};

// 2. THE STORY BEHIND MOVE IT: three stages (Problem, Idea, Journey). All text is the original story, regrouped.
export const STORY = {
  label: "How it all started",
  title: "The Story Behind Move It",
  lead: "I Just Wanted a New Laptop. That's literally it.",
  problem: {
    title: "The Problem",
    intro: "I was getting a new laptop and wanted to move everything from the old one.",
    things: ["Files", "Folders", "Photos", "Videos", "Documents", "Everything"],
    think: "I thought it would be simple.",
    plan: ["Find an app.", "Connect two laptops.", "Click Transfer.", "Done."],
    but: "Except finding the right solution wasn't as easy as I expected.",
    nots: ["I didn't want complicated migration tools.", "I didn't want unnecessary cloud uploads.", "I didn't want to spend hours figuring out what goes where."],
    want: "I just wanted one simple thing:",
    quote: "Select what I need. Transfer it. Get on with life.",
    how: "How hard could that be?",
    end: "Well... that question started everything."
  },
  idea: {
    title: "The Idea",
    head: "So I Decided to Build It Myself.",
    lead: "Because apparently, building an application sounded easier than finding one.",
    quote: ["\u201cI'm going to build a one-click data migration application.\u201d", "Seemed simple enough."],
    a: "I had the idea. I had the motivation.",
    b: "There was just one tiny problem.",
    c: "I wasn't exactly a professional software developer."
  },
  journey: {
    title: "The Journey",
    head: "I Used to Make Fun of Vibe Coders.",
    yes: "Yes. Seriously.",
    me: "I was the person saying:",
    said: ["\u201cReal developers write code.\u201d", "\u201cYou can't just ask AI to build an application.\u201d", "\u201cVibe coding? Come on!\u201d"],
    then: "And then I decided to build an entire application.",
    flex: "Suddenly, my opinions became... flexible.",
    before: "\u201cAI can't build real software.\u201d",
    after: "\u201cClaude, ChatGPT... I have a small problem.\u201d",
    end: "Actually, it wasn't small.",
    moreLabel: "From a simple idea to a lot of debugging",
    steps: [
      { t: "The Learning Curve", p: ["I knew some C, some C++, and a little HTML.", "Apparently, I was about to learn a lot more."] },
      { t: "Meet My AI Assistants", p: ["Claude and ChatGPT became important parts of my development journey.", "I brought the ideas. They helped me explore solutions, understand code, and work through problems."], logos: true },
      { t: "The Debugging Era", p: ["It worked.", "Then it didn't.", "Then I changed something.", "Then something else stopped working.", "Classic development experience."] },
      { t: "Move It Takes Shape", p: ["One feature became another. Another became ten.", "And eventually, my little idea started looking like a real application."] }
    ],
    reality: {
      title: "No, I Didn't Build It With Magic.",
      body: "Just curiosity, late-night ideas, AI-assisted coding, debugging, learning, and a questionable number of \u201cWhy isn't this working?\u201d moments.",
      a: "I am still learning. I am still improving.",
      b: "And Move It is growing with me."
    }
  }
};

// 3. EVERYTHING MOVE IT CAN DO: four groups. "main" is always visible, "more" sits in an expandable part of the card.
// Every feature below was already listed on the old site; nothing new is claimed.
export const FEATURES = {
  label: "Beyond file sharing",
  title: "Everything Move It Can Do",
  lead: "Move It is not just a file sender. It is the whole new-laptop checklist, in one app.",
  groups: [
    {
      icon: "Link", tag: "Move", title: "File Transfer & Migration",
      main: [
        ["Move Between Devices", "Transfer data between supported Windows computers, Android phones, and tablets."],
        ["Choose What Matters", "Select individual files, multiple files, or folders instead of transferring everything blindly."],
        ["Your Whole Android, on Your Laptop", "Photos, videos, audio, contacts, your app list and a sign-in checklist move to a Windows laptop in one guided run. No cloud, no cable fuss."]
      ],
      more: [
        ["Phone to Phone Migration", "Move photos, files, contacts, call history and calendar to a new phone. Even an iPhone can send files by scanning a QR code."],
        ["Laptop to Phone", "Send files the other way, just as easily."],
        ["Share by Link", "Anyone opens it in a browser and downloads."],
        ["Local Transfers", "Move data over supported local network connections without relying on cloud storage."],
        ["Wireless or Wired", "Use supported wireless connections or USB tethering where available."],
        ["Know What's Happening", "See transfer progress and useful information while your data moves."],
        ["Resume, Don't Restart", "If the connection drops, continue where it stopped. Files already verified are not sent again."],
        ["Encrypted, Never Overwritten", "Transfers are encrypted and checked with a pairing code. Existing files are kept, or backed up first."],
        ["Your Data Stays Yours", "Move It is designed around direct device-to-device transfers rather than requiring a cloud account."]
      ],
      chipsTitle: "What it moves",
      chips: ["Files", "Folders", "Photos", "Videos", "Music", "Documents", "Contacts", "Call history", "Calendar", "Text messages", "Apps", "A whole phone"]
    },
    {
      icon: "Refresh", tag: "Updates", title: "Software & Driver Updates",
      main: [
        ["App Updates in One Place", "See which apps on your laptop have a newer version and update them from the official source, one confirmation at a time."],
        ["Update the Drivers", "A fresh laptop wants fresh drivers too. Move It asks Windows Update what is newer for this laptop, you tick what you want, and it can make a restore point first. Windows asks once for administrator permission, and some drivers need a restart."]
      ],
      more: [
        ["Windows Apps, Installed for You", "Move It checks the apps on your phone, finds their official Windows versions (winget and Microsoft Store) and installs the ones you approve."]
      ]
    },
    {
      icon: "Disk", tag: "Storage", title: "Storage & Folder Management",
      main: [
        ["Storage Manager", "See where your space actually went, by category, and clear it up without guessing."],
        ["Junk and Duplicate Cleaner", "Scan for junk files and duplicate copies, then remove only what you choose."]
      ],
      more: [
        ["Auto-Organize Folders", "Desktop and Downloads arrive messy. Sort them by rules, and keep them sorted in the background as new files arrive."]
      ]
    },
    {
      icon: "Sync", tag: "Backup", title: "Backup & Synchronization",
      main: [
        ["Folder Sync", "Keep chosen folders matched across devices, with a dashboard that shows what changed."],
        ["Back Up to an External Drive", "Copy what matters to a drive you own, with progress you can follow."]
      ],
      more: [
        ["Scheduled Transfers", "Set a transfer for later and let it run while you get on with your day."]
      ]
    }
  ]
};

// 4. HOW IT WORKS
export const HOW = {
  label: "No rocket science required",
  title: "Three Steps. That's the Idea.",
  steps: [
    ["Link", "Connect Devices", "Open Move It on your devices and establish a connection."],
    ["Select", "Select Data", "Choose the files, folders, and supported data you actually want to move."],
    ["Play", "Transfer Files", "Start the transfer and follow its progress."]
  ],
  end: "That's it. No unnecessary drama."
};

// 5. FAQ: 8 essential questions in 4 expandable groups. Answers are HTML. {{SHA}} is replaced by the real fingerprint.
export const FAQ_GROUPS = [
  {
    name: "Compatibility",
    items: [
      {
        q: "Which devices and directions work?",
        a: "<p>Windows 10 or 11, and Android 7.0 or newer. Laptop to laptop, phone to laptop (both ways) and phone to phone are all in the app. Install Move It on both devices; for phone and laptop, pair with the QR code.</p><p>Phone to phone works on the same Wi-Fi, or one phone joins the other's hotspot. On Android 10 or newer there is also Wi-Fi Direct (new): the receiving phone shows a QR code and the other phone joins it, with no shared network. If a phone does not support it, use Wi-Fi or a hotspot. You can send chosen files, or move photos, files, contacts, call history, calendar events and apps to a new phone.</p><p>There is no iPhone app. Apple wants $99 a year and a Mac before my app may even say hello. I have a laptop, a phone and vibes. In the meantime an iPhone can still send files to a laptop that runs Move It: scan the QR code with the camera.</p>"
      },
      {
        q: "Does it need the internet, an account or a cable?",
        a: "<p>Internet only to download the app. Moving files needs no internet: the devices only have to share a Wi-Fi network, or be connected with a USB cable and USB tethering (the app shows the steps). There is no account and no sign-in.</p>"
      }
    ]
  },
  {
    name: "Security & Privacy",
    items: [
      {
        q: "What can the app see, and is it encrypted?",
        a: "<table class=\"perms\">\n<tr><td>Photos, videos, audio</td><td>To copy the files you choose.</td></tr>\n<tr><td>All files access</td><td>Only for moving everything to a new phone, so files keep their folders.</td></tr>\n<tr><td>Contacts, call history, calendar</td><td>Only when you pick them for a phone to phone move.</td></tr>\n<tr><td>Installed apps</td><td>Names, and the app files only when you move apps to a new phone.</td></tr>\n<tr><td>Text messages</td><td>Only for Save a copy of text messages and Put text messages back in Settings. Optional.</td></tr>\n<tr><td>Wi-Fi and wake lock</td><td>Keeps Wi-Fi fast and the phone awake during a transfer.</td></tr>\n</table>\n<p><span class=\"good\">Never:</span> passwords, sign-ins, Wi-Fi passwords or other apps' data. Text messages are only read when you tap Save a copy of text messages in Settings, and that copy is a file on your own phone. To put messages back, Move It is the default SMS app only while it adds them, then you choose your normal SMS app again (picture messages are not restored). Nothing is sent until you start a transfer.</p>\n<p>" + PRIVACY_NOTE + "</p>"
      },
      {
        q: "Will it mess up my files?",
        a: "<p>Move It copies files. It does not delete or change the originals, and it does not overwrite files that already exist on the destination. Still, keep a backup of anything you cannot lose. That is good advice for every app, including this one.</p>"
      }
    ]
  },
  {
    name: "Installation",
    items: [
      {
        q: "Chrome or Play Protect calls it a threat. Is it a virus?",
        a: "<p>No. These warnings appear for every app installed from outside the Play Store, and for apps Google has not seen yet. Move It also asks for access to photos and contacts, and scanners are cautious about that by design. Install it only from this page, and you can check the fingerprint in the next question.</p><p>" + SAMSUNG_NOTE + "</p>"
      },
      {
        q: "How do I check the file is genuine, or remove the app?",
        a: "<p>Every build is made automatically by GitHub from the project's code. Fingerprint (SHA-256) of the current file:</p><p><code data-sha>{{SHA}}</code></p><p>Compare it with an app such as Hash Droid. If it differs, do not install the file.</p><p>To remove the app, long-press the Move It icon and tap App info, then Uninstall. Files already copied stay where they are.</p>"
      }
    ]
  },
  {
    name: "Troubleshooting",
    items: [
      {
        q: "How do I fix connection problems?",
        a: "<p>Check that both devices are on the same Wi-Fi (or one is on the other's hotspot), and that the laptop's Windows Firewall allows Move It. On the phone, keep the Ready to Receive screen open. If search finds nothing, use the QR code or type the address shown on the other device.</p>"
      },
      {
        q: "Who made this, and what if I find a bug?",
        a: "<p>Aryan Gupta: a beginner who knows C, C++ and a little HTML, with a lot of help from ChatGPT and Claude. The full story is <a href=\"#story\">here</a>. Most of the code came from asking AI for it, then fixing what broke (vibe coding), so bugs are possible. If you find one, please report it on <a href=\"" + ISSUES + "\">GitHub</a>.</p>"
      }
    ]
  }
];

// 6. FINAL DOWNLOAD
export const CTA = {
  label: "Your turn",
  title: "It Started With a Laptop. Now It Moves Anything.",
  body: "Old laptop to new laptop was only the beginning. Phone to laptop, laptop to phone, phone to phone, or to anyone with a link.",
  small: "Free. No account. Built by one person, improved with every update.",
  trust: [
    ["Gift", "Free, no account"],
    ["CloudOff", "No cloud in between"],
    ["Lock", "Encrypted, 4-digit check"],
    ["Usb", "Wi-Fi, hotspot or USB"]
  ],
  req: "Windows 10 or 11 \u00b7 Android 7 or newer"
};

// 7. FOOTER
export const FOOT = {
  tag: "Your Data. Your Devices. Your Control.",
  last: "Started with a new laptop. Turned into something much bigger."
};

// MOVE IT LOCAL CHAT. Keep this list to what the app does today; anything not built yet goes under "Planned".
export const CHAT = {
  label: "Move It Local Chat",
  title: "Your Devices. Your Conversations. Your Control.",
  lead: "Communicate and share files between your Windows and Android devices using private, device-controlled connections. Chats are temporary by design: they are encrypted while they travel and erased automatically.",
  status: "Local Chat is part of the download. Choose Local Chat or Web Chat when you start. Global Chat (over the internet) is inside Local Chat.",
  groups: [
    { name: "Available", items: [
      "Messaging between Windows and Android",
      "Pairing with a QR code or invitation, approved by you",
      "Private groups where the owner decides who joins",
      "End-to-end encryption (not independently audited)",
      "File sharing, with drag and drop on Windows",
      "Receiving in the background, with a visible notification",
      "Disposable chats: messages are erased automatically after a short time (5 minutes unless you change it), plus one-view messages",
      "Global Chat: paired devices over the internet, only while you allow it",
      "Web Chat: a temporary chat in any browser, encrypted with a key inside the link, with file sharing up to 10 MB, started from a laptop or a phone. Run it on this Wi-Fi (locally) or over the internet (globally), for 15 minutes, 1 hour, 3 hours or until you stop it",
      "Web Chat on Android keeps running in the background, with a notification that has Stop and +15 min. A local chat can be made global later. A global link goes through a free relay, so share it only with people you trust",
      "Web Chat messages and files disappear after 5 minutes and nothing is saved"
    ] },
    { name: "Planned", items: ["Support for more platforms"] }
  ],
  note: "One-view and disappearing messages cannot stop someone from taking a photo or screenshot, or keeping a copy outside the app."
};
