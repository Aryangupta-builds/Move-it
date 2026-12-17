namespace MoveIt;

// Offline search understanding for both search boxes: plain questions (English or Hinglish), small typos, a short FAQ.
static class SearchText
{
    static readonly HashSet<string> Filler = new(("how to do i a an the is are can my me of in on for with what where please want need " +
        "kaise kare karein karen karu karun karna kru hai he hain ko se ka ki ke mein mai main mera meri kya kahan kaha hota hoga").Split(' '));
    static readonly Dictionary<string, string> Same = new()
    {
        ["bheje"] = "send", ["bhejen"] = "send", ["bhejna"] = "send", ["bhejein"] = "send", ["bheju"] = "send", ["transfer"] = "send",
        ["mangaye"] = "receive", ["lena"] = "receive", ["recieve"] = "receive", ["badle"] = "change", ["badlen"] = "change", ["badalna"] = "change",
        ["files"] = "file", ["mobile"] = "phone", ["tablet"] = "phone", ["computer"] = "laptop", ["pc"] = "laptop",
    };

    public static string[] Words(string text) => text.ToLowerInvariant()
        .Split(new[] { ' ', ',', '.', '?', '!', '/', '-', '(', ')', ':' }, StringSplitOptions.RemoveEmptyEntries)
        .Where(w => !Filler.Contains(w)).Select(w => Same.GetValueOrDefault(w, w)).ToArray();

    // every meaningful word must be found: as the start of a word, or (4+ letters) one typo away
    public static bool Matches(string[] query, string text)
    {
        if (query.Length == 0) return false;
        var have = Words(text);
        return query.All(q => have.Any(h => h.StartsWith(q, StringComparison.Ordinal) || (q.Length >= 4 && OneEdit(q, h))));
    }

    static bool OneEdit(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        int i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        if (a.Length == b.Length)
            return i == a.Length || a[(i + 1)..] == b[(i + 1)..] || (i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && a[(i + 2)..] == b[(i + 2)..]);
        return a.Length > b.Length ? a[(i + 1)..] == b[i..] : a[i..] == b[(i + 1)..];
    }
}

public sealed partial class MainWindow
{
    sealed record Help(string Question, string Keywords, string Answer, Action Open);

    void OpenSettingsAt(int section) { OpenSettings_Click(this, null!); ShowSettingsSection(section); }

    List<Help> HelpFor(string query)
    {
        var all = new List<Help>
        {
            new("How to send a file", "send file photo video share phone laptop", "Click Send, pick the files, then choose the device.", () => OpenSendIntent()),
            new("How to receive a file", "receive file get download from phone laptop", "Click Receive, start sending on the other device, then click Allow.", () => OpenReceiveRadar()),
            new("How to connect a phone", "connect pair phone qr code scan", "Click Receive, then scan the QR code with the phone. Same Wi-Fi.", () => OpenReceiveRadar()),
            new("Where are received files saved", "saved folder location file received change save", "Settings > General > Default save folder.", () => OpenSettingsAt(0)),
            new("How to change the device name", "change device name rename", "Settings > General > Device name.", () => OpenSettingsAt(0)),
            new("How to turn on dark mode", "dark light theme mode colour color appearance", "Settings > Appearance > Theme.", () => OpenSettingsAt(1)),
            new("Devices are not connecting", "not connect connecting problem network wifi slow fail visible", "Use the same Wi-Fi, allow Move It in the firewall, then check connections.", () => Links_Click(this, null!)),
            new("How to see past transfers", "history past old transfers", "Open Transfer History.", () => OpenHistory_Click(this, null!)),
            new("How to free up space", "clean junk space storage full free delete", "Use Clean junk files, under More.", () => JunkClean_Click(this, null!)),
            new("How to back up files", "backup back up usb drive copy safe", "Use Back up to an external drive, under More.", () => DriveBackup_Click(this, null!)),
        };
        if (cfg.ChatEnabled) all.Add(new("How to chat with another device", "chat message talk local web browser", "Open Local Chat for paired devices.", () => { _ = OpenChat("Local Chat"); }));
        var words = SearchText.Words(query);
        return all.Where(h => SearchText.Matches(words, h.Question + " " + h.Keywords)).ToList();
    }
}
