namespace MoveIt;

// The local knowledge base: intents (actions and settings), help articles and known errors. Add entries here, not in the UI code.
public static class SearchKnowledge
{
    static SearchDoc A(string id, string title, string caption, string words, string action, string[]? phrases = null, string context = "")
        => new(id, SearchGroup.Action, title, caption, words, action, phrases, context);
    static SearchDoc S(string id, string title, string caption, string words, string action, params string[] phrases)
        => new(id, SearchGroup.Setting, title, caption, words, action, phrases);
    static SearchDoc H(string id, string title, string answer, string words, string action, string[]? phrases = null, string context = "")
        => new(id, SearchGroup.Help, title, answer, words, action, phrases, context);

    public static readonly SearchDoc[] Intents =
    {
        A("send", "Send files", "Choose files, then the device", "send file photo video transfer share", "send", new[] { "send photo", "file transfer" }, "transfer"),
        A("receive", "Receive files", "Wait for a phone or laptop", "receive get download", "receive", null, "transfer"),
        A("globallink", "Global Link", "Share files over the internet with a link", "global link internet share", "sharelink", new[] { "global link", "share globally" }),
        S("theme", "Dark mode and theme", "System, Light or Dark", "dark light theme appearance", "theme", "dark", "dark mode", "make it dark", "light mode", "dark karo"),
        S("notify", "Finished transfer notification", "Notify me when a transfer finishes", "notification alert", "notify", "notifications", "notification"),
        S("startup", "Start with Windows", "Open Move It when you sign in", "startup autostart boot", "startup", "startup", "auto start"),
        S("tray", "Keep in the system tray", "Stay running when the window closes", "tray background minimize", "tray", "tray"),
    };

    public static readonly SearchDoc[] Help =
    {
        H("h-send", "How to send a file", "Click Send, pick the files, then choose the device.", "send file photo video share phone laptop", "send", new[] { "file kaise bheje" }, "transfer"),
        H("h-receive", "How to receive a file", "Click Receive, start sending on the other device, then click Allow.", "receive file get from phone laptop", "receive", null, "transfer"),
        H("h-pair", "How to connect a phone", "Click Receive and scan the QR code with the phone. Use the same Wi-Fi.", "connect pair phone qr code scan", "receive", null, "transfer"),
        H("h-backup", "How to back up files", "Open Back up to an external drive and follow the steps. Keep the drive plugged in until it finishes.", "backup usb drive copy safe", "backup", new[] { "backup kaise kare", "backup" }, "backup"),
        H("h-restore", "How to restore a backup", "Open Restore a backup and pick the backup you made.", "restore recover backup", "restore", null, "backup"),
        H("h-space", "How to free up space", "Use Clean junk files to review temporary files, or Storage manager to find big files. Check the list before removing anything.", "clean junk space storage full free delete", "junk", new[] { "free space", "free up space", "clean my pc" }),
        H("h-slow-pc", "My laptop feels slow", "Possible reasons include a nearly full disk or old apps. Look at Storage manager and Clean junk files first. Move It cannot tell the exact cause.", "slow laptop performance speed", "storage", new[] { "laptop slow", "pc slow" }),
        H("h-hib", "What is hibernation", "Windows saves what is open to disk and turns the laptop off. It uses a large file (hiberfil.sys). The tool shows it before any change.", "hibernation hibernate hiberfil sleep power", "hibernation", new[] { "what is hibernation", "hibernate" }),
        H("h-firewall", "Windows Firewall and Move It", "The firewall can block other devices. The Firewall tool previews the rule first and Windows asks for administrator permission. Keep the firewall on.", "firewall allow blocked network administrator permission", "firewall", new[] { "firewall" }),
        H("h-update", "How to update apps", "Open Auto updater for apps, check the list, then choose what to update. Some installs ask for administrator permission.", "update app upgrade winget", "appupdates", new[] { "update my apps", "update apps" }, "updater"),
        H("h-drivers", "About driver updates", "The driver tool looks for updates. The Microsoft Store edition cannot install drivers itself and points you to Windows Update.", "driver update store edition", "drivers", null, "updater"),
        H("h-editions", "Store edition and Full edition", "The Store edition cannot do some things, such as automatic background updates and installing drivers.", "store full setup edition difference missing", "settings", new[] { "store vs full" }),
        H("h-saved", "Where are received files saved", "See Settings > General > Default save folder.", "saved folder location received file", "settings", null, "transfer"),
        H("h-name", "How to change the device name", "Settings > General > Device name.", "change device name rename", "settings"),
        H("h-history", "How to see past transfers", "Open Transfer History.", "history past old transfer", "history"),
    };

    // Known problems. Id is a search identifier. Causes are "possible" unless the app's own message states them.
    static SearchDoc E(string id, string title, string module, string explain, string causes, string fixes, string words, string action, string context, params string[] phrases)
        => new(id, SearchGroup.Trouble, title, $"{explain}\nPossible causes: {causes}\nTry: {fixes}\n{module} \u2022 {id}", words + " " + id, action, phrases, context);

    public static readonly SearchDoc[] Errors =
    {
        E("MI-NET-01", "Devices are not connecting", "Connection", "This laptop and the other device cannot reach each other.",
          "different Wi-Fi, firewall blocking, guest network that separates devices.", "join the same Wi-Fi, check the firewall rule, then run Check connections.",
          "connect network phone laptop visible reach problem", "links", "transfer", "phone connect nahi ho raha", "phone not connecting", "connection problem"),
        E("MI-NET-02", "Transfer fails or stops", "File Transfer", "A transfer did not finish. The exact cause is not known from here.",
          "weak Wi-Fi, laptop going to sleep, a file in use, not enough space on the receiver.", "keep both devices awake and close, check free space, then send again.",
          "send transfer fail stopped stuck slow", "links", "transfer", "why is my transfer failing", "transfer failed"),
        E("MI-NET-03", "Encrypted connection could not be set up", "Security", "The two devices could not start a secure connection.",
          "different Move It versions, or many wrong codes.", "update both devices, or wait a few minutes. Do not turn security off.",
          "encrypted connection secure code wrong version", "links", "transfer"),
        E("MI-GL-01", "Global link does not work", "Global Link", "The internet link could not be created.",
          "no internet, or the tunnel helper (cloudflared) is missing or could not start.", "check the internet, or use a local link instead.",
          "global link internet cloudflared start", "sharelink", "transfer", "global link not working"),
        E("MI-BK-01", "Backup could not be verified", "Backup", "The app says nothing was replaced. The copy did not pass its check.",
          "drive removed or failing, a file changed during the copy.", "reconnect the drive and run the backup again.",
          "backup verify failed drive", "backup", "backup", "backup failed"),
        E("MI-UP-01", "An app does not update", "App Updater", "Windows' installer (winget) did not finish the update.",
          "app is open, permission refused, winget missing or out of date.", "close the app, check again, and allow the Windows permission prompt if you trust the app.",
          "update app fail winget problem", "appupdates", "updater", "update failed"),
    };

    public static IEnumerable<SearchDoc> All => Intents.Concat(Help).Concat(Errors);
}
