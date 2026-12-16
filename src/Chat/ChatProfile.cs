using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat, profiles (Phase 6b). Each device has an OWN profile (a name, a small photo and its kind: laptop, phone or tablet) that it tells every paired device over the
// encrypted chat connection ({"t":"prof"}, only to a device that announced the "prof1" capability). The profile of another device is kept here too.
// Rules: the name is at most 40 characters without control characters; the photo is a square JPEG of at most 40,000 bytes (it is made small BEFORE it is saved or sent); a profile
// with an older version number never replaces a newer one; a profile is accepted only over the authenticated connection of that device. Both files are sealed (ChatVault) like devices.json.
// What the person types as a nickname for a contact always wins on this laptop (see NameOf).
public sealed record ChatOwnProfile(string Name, string Photo, long Ver);                    // Photo = base64 of a JPEG ("" = none)
public sealed record ChatPeerProfile(string Name, string Kind, string Photo, long Ver);      // Kind = "laptop", "phone", "tablet" or "" (not told)

public static class ChatProfiles
{
    public const int MaxName = 40, MaxPhotoBytes = 40_000;
    public const string OwnKind = "laptop";   // this app runs on Windows

    static readonly object gate = new();
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat");
    static string OwnFile => Path.Combine(Dir, "profile.json");
    static string PeersFile => Path.Combine(Dir, "peer-profiles.json");
    static ChatOwnProfile? ownCache;
    static Dictionary<string, ChatPeerProfile>? peersCache;

    /// no control characters, trimmed, at most MaxName characters (never cut in the middle of an emoji)
    public static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) if (!char.IsControl(ch)) sb.Append(ch);
        var t = sb.ToString().Trim();
        if (t.Length > MaxName) { var n = MaxName; if (char.IsHighSurrogate(t[n - 1])) n--; t = t[..n].TrimEnd(); }
        return t;
    }

    static bool ValidPhoto(string b64)
    {
        try
        {
            if (b64.Length > MaxPhotoBytes / 3 * 4 + 8) return false;
            var b = Convert.FromBase64String(b64);
            return b.Length is >= 8 and <= MaxPhotoBytes && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;   // a JPEG, nothing else
        }
        catch { return false; }
    }

    // ---- own profile
    public static ChatOwnProfile Own()
    {
        lock (gate)
        {
            if (ownCache != null) return ownCache;
            try
            {
                var json = ChatVault.ReadText(OwnFile, "profile", "own", out _);
                var p = json == null ? new ChatOwnProfile("", "", 0) : JsonSerializer.Deserialize<ChatOwnProfile>(json) ?? new ChatOwnProfile("", "", 0);
                ownCache = new ChatOwnProfile(Clean(p.Name), p.Photo.Length > 0 && ValidPhoto(p.Photo) ? p.Photo : "", p.Ver);
                if (ownCache.Name.Length == 0)
                {
                    // nobody is asked for a name: a random one is made once and kept (the person can still change it in the profile)
                    var named = new ChatOwnProfile(WebChat.Anon(), ownCache.Photo, Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ownCache.Ver + 1));
                    Directory.CreateDirectory(Dir);
                    ChatVault.WriteText(OwnFile, "profile", "own", JsonSerializer.Serialize(named));
                    ownCache = named;
                }
                return ownCache;
            }
            catch { return new ChatOwnProfile("", "", 0); }   // locked or damaged: nothing is shown or sent, and nothing is cached
        }
    }

    /// saves the own profile. [photoB64]: null = keep the photo, "" = remove it, otherwise a JPEG (base64). Throws when it cannot be saved.
    public static void SetOwn(string name, string? photoB64)
    {
        lock (gate)
        {
            var old = Own();
            var photo = photoB64 ?? old.Photo;
            if (photo.Length > 0 && !ValidPhoto(photo)) throw new InvalidOperationException("The photo is not a valid small picture.");
            var next = new ChatOwnProfile(Clean(name), photo, Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), old.Ver + 1));
            Directory.CreateDirectory(Dir);
            ChatVault.WriteText(OwnFile, "profile", "own", JsonSerializer.Serialize(next));
            ownCache = next;
        }
    }

    /// the frame that tells a paired device who we are
    public static object Frame() { var o = Own(); return new { t = "prof", v = 1, name = o.Name, kind = OwnKind, ver = o.Ver, photo = o.Photo }; }

    // ---- profiles of other devices
    static Dictionary<string, ChatPeerProfile> Peers()
    {
        if (peersCache != null) return peersCache;
        try
        {
            var json = ChatVault.ReadText(PeersFile, "profile", "peers", out _);
            var d = json == null ? new() : JsonSerializer.Deserialize<Dictionary<string, ChatPeerProfile>>(json) ?? new();
            return peersCache = d;
        }
        catch { return new(); }   // locked or damaged: no profiles are shown, nothing is cached
    }

    static void StorePeers(Dictionary<string, ChatPeerProfile> d)
    {
        Directory.CreateDirectory(Dir);
        ChatVault.WriteText(PeersFile, "profile", "peers", JsonSerializer.Serialize(d));
        peersCache = d;
    }

    public static ChatPeerProfile? Peer(string id) { lock (gate) return Peers().TryGetValue(id, out var p) ? p : null; }

    /// a profile that a paired device sent. true = it was new and is stored. Anything wrong with it (too long, not a JPEG, older version) is dropped.
    public static bool AcceptPeer(string id, string? name, string? kind, string? photoB64, long ver)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64 || ver < 0) return false;
        var k = kind is "phone" or "tablet" or "laptop" ? kind : "";
        var photo = string.IsNullOrEmpty(photoB64) || !ValidPhoto(photoB64) ? "" : photoB64;
        try
        {
            lock (gate)
            {
                var all = new Dictionary<string, ChatPeerProfile>(Peers());
                if (all.TryGetValue(id, out var old) && old.Ver >= ver) return false;
                all[id] = new ChatPeerProfile(Clean(name), k, photo, ver);
                StorePeers(all);
                return true;
            }
        }
        catch { return false; }
    }

    public static void ForgetPeer(string id)
    {
        try { lock (gate) { var all = new Dictionary<string, ChatPeerProfile>(Peers()); if (all.Remove(id)) StorePeers(all); } } catch { }
    }

    /// the name shown for a paired device: the nickname the person typed, else the name the device told us, else the name it paired with
    public static string NameOf(ChatDevice d)
    {
        if (d.Nickname.Length > 0) return d.Nickname;
        var p = Peer(d.Id);
        return p != null && p.Name.Length > 0 ? p.Name : d.Name;
    }

    public static string KindOf(string id) => Peer(id)?.Kind ?? "";
}
