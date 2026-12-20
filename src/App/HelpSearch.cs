namespace MoveIt;

// Offline search understanding for both search boxes: plain questions (English or Hinglish), small typos, synonyms ("destination" = "folder",
// "dark" = "theme"), word endings, and a score so the best answer comes first.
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

    // words that mean the same thing for a setting: every word of a group becomes the first word of the group, on both sides (query and text)
    static readonly Dictionary<string, string> Canon = BuildCanon();
    static Dictionary<string, string> BuildCanon()
    {
        var d = new Dictionary<string, string>();
        void G(string canon, string words) { foreach (var w in words.Split(' ')) d[w] = canon; d[canon] = canon; }
        G("theme", "dark night black light theme appearance colour color look");
        G("folder", "destination location path directory folder place");
        G("tool", "utility utilities tool extra util utils");
        G("start", "startup autostart boot launch login logon signin sign start");
        G("tray", "tray background minimize minimise");
        G("clipboard", "clipboard clip paste");
        G("name", "name rename nickname hostname");
        G("network", "wifi wlan network internet ethernet connection connect");
        G("speed", "speed fast faster slow performance perf turbo efficiency");
        G("notify", "notify notification alert toast popup");
        G("update", "update upgrade version");
        G("password", "password passcode pin");
        G("privacy", "privacy private security secure encrypt encryption");
        G("chat", "chat message talk");
        G("phone", "phone android iphone ios");
        G("language", "language lang");
        return d;
    }

    // words that only say WHAT to do ("change", "turn", "show"): they never have to be found, they only add to the score
    static readonly HashSet<string> Soft = new("change set turn switch toggle enable disable off show hide option setting mode button feature file make use get let allow".Split(' '));

    static readonly char[] Seps = { ' ', ',', '.', '?', '!', '/', '-', '(', ')', ':', ';', '\u203A', '\u2022' };

    static string Stem(string w)
    {
        if (w.Length > 4 && w.EndsWith("ies", StringComparison.Ordinal)) return w[..^3] + "y";
        if (w.Length > 3 && w[^1] == 's' && !w.EndsWith("ss", StringComparison.Ordinal) && !w.EndsWith("us", StringComparison.Ordinal) && !w.EndsWith("is", StringComparison.Ordinal)) return w[..^1];
        return w;
    }

    static string Norm(string w)
    {
        if (Same.TryGetValue(w, out var s)) w = s;
        if (Canon.TryGetValue(w, out var c)) return c;
        w = Stem(w);
        return Canon.TryGetValue(w, out c) ? c : w;
    }

    public static string[] Words(string text) => text.ToLowerInvariant()
        .Split(Seps, StringSplitOptions.RemoveEmptyEntries)
        .Where(w => !Filler.Contains(w)).Select(Norm).ToArray();

    // every meaningful word must be found: as the start of a word, or (4+ letters) one typo away
    public static bool Matches(string[] query, string text)
    {
        if (query.Length == 0) return false;
        var have = Words(text);
        return query.All(q => Match(q, have) > 0);
    }

    // ---- scored search (settings)
    public sealed class Parsed
    {
        public string[][] Hard = Array.Empty<string[]>();   // every one of these must be found; each word with the meanings it may have
        public string[] Soft = Array.Empty<string>();       // "change", "turn", "show"...: only add to the score
        public string[] Raw = Array.Empty<string>();
    }

    public static Parsed Parse(string text)
    {
        var raw = text.ToLowerInvariant().Split(Seps, StringSplitOptions.RemoveEmptyEntries).Where(w => !Filler.Contains(w)).ToArray();
        bool IsSoft(string w) => Soft.Contains(Stem(Same.GetValueOrDefault(w, w)));
        var hard = raw.Where(w => !IsSoft(w)).ToArray();
        var soft = raw.Where(IsSoft).Select(Norm).ToArray();
        if (hard.Length == 0) { hard = raw; soft = Array.Empty<string>(); }
        else if (raw.Any(w => w is "destination" or "location" or "path" or "directory" or "kahan")) soft = soft.Append("save").ToArray();   // asking for a place also means "save"
        return new Parsed { Hard = hard.Select(Variants).ToArray(), Soft = soft, Raw = raw };
    }

    // the word as typed, plus: when it is only the start of a synonym ("dar" -> "dark" -> theme), that meaning too
    static string[] Variants(string raw)
    {
        var set = new List<string> { Norm(raw) };
        if (raw.Length >= 3)
            foreach (var kv in Canon)
                if ((kv.Key.StartsWith(raw, StringComparison.Ordinal) || (kv.Key.Length >= 4 && OneEdit(raw, kv.Key))) && !set.Contains(kv.Value)) set.Add(kv.Value);
        return set.ToArray();
    }

    // 2 = the same word, 1 = same word with a typo / another ending / still being typed, 0 = not there
    static int Match(string q, string[] tokens)
    {
        int best = 0;
        foreach (var h in tokens)
        {
            if (h == q) return 2;
            if (h.StartsWith(q, StringComparison.Ordinal)
                || (q.Length >= 4 && h.Length >= 4 && q.StartsWith(h, StringComparison.Ordinal) && q.Length - h.Length <= 3)
                || (q.Length >= 5 && OneEdit(q, h))) best = 1;
        }
        return best;
    }

    /// 0 = not a match. Higher = better. A word in the title counts most, then the description, then the section name.
    /// loose = true: one matching word is enough (used only when nothing matched all of them).
    public static int Score(Parsed q, string[] title, string[] caption, string[] section, bool loose = false)
    {
        int total = 0, found = 0, inTitle = 0;
        foreach (var variants in q.Hard)
        {
            int best = 0; bool t = false;
            foreach (var v in variants)
            {
                int mt = Match(v, title), mc = Match(v, caption), ms = Match(v, section);
                int val = mt == 2 ? 10 : mt == 1 ? 7 : mc == 2 ? 5 : mc == 1 ? 3 : ms > 0 ? 2 : 0;
                if (val > best) best = val;
                if (mt > 0) t = true;
            }
            if (best == 0) { if (!loose) return 0; continue; }
            total += best; found++; if (t) inTitle++;
        }
        if (found == 0) return 0;
        if (inTitle == q.Hard.Length) total += 6;   // everything typed is in the title: that is the setting
        foreach (var sw in q.Soft) { if (Match(sw, title) > 0) total += 2; else if (Match(sw, caption) > 0) total += 1; }
        return total;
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
