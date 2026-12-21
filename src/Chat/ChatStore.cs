using System.Net;
using System.Text.Json;

namespace MoveIt;

// Local Chat, messages kept on this laptop (Phase 3): %LocalAppData%\MoveIt\chat\history\<device id>.json, one file per conversation.
// Saved sealed (ChatVault.cs: AES-256-GCM, key wrapped by Windows DPAPI for this Windows account). Files from earlier versions are plain text until they are read once, then they are saved sealed.
// Status of a message that this laptop sent: sending, sent (written to the connection), delivered (the other device confirmed it), failed. Received: "received".
public sealed record ChatMsg(string Id, bool Mine, long Ts, long Seq, string Text, string Status, long Ttl = 0, long Expires = 0, int View = 0);   // Ttl: seconds after delivery. Expired: Text is emptied, the ID stays
// View (Phase 8B, one-view message): 0 = a normal message, 1 = one-view and not opened yet (the text is still stored), 2 = opened (the text is erased on both devices, only a note stays),
// 3 = expired before it was opened (the text is erased). An unopened one-view message lives at most OneViewDays on each device (Ttl/Expires, the same erasing as disappearing messages).
// Status "viewed" (received side): opened here, the sender was not told yet. It is told again whenever the device connects, until it confirms.

public static class ChatStore
{
    const int MaxPerChat = 2000;   // the oldest messages are dropped after that (resource limit)
    static readonly object gate = new();
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "history");
    static long Ms() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static string PathFor(string peer)
    {
        var safe = new string(peer.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_').ToArray());   // an ID can never point outside the folder
        if (safe.Length == 0 || safe.Length > 64) throw new InvalidOperationException("Not a valid device ID.");
        return Path.Combine(Dir, safe + ".json");
    }

    static long nextDue;   // 0 = not checked since the start
    static long lastSweep;

    static string TimerFile(string peer) => Path.ChangeExtension(PathFor(peer), ".timer");
    public static long Timer(string peer) { try { return long.TryParse(File.ReadAllText(TimerFile(peer)), out var t) ? (t <= 0 ? 300 : Math.Min(t, 604_800)) : 300; } catch { return 300; } }   // no "Never": 5 minutes unless another time was picked
    public static void SetTimer(string peer, long seconds) { Directory.CreateDirectory(Dir); File.WriteAllText(TimerFile(peer), seconds.ToString()); }

    // Mute (Phase 5): no notification for new messages of this device. Messages are still received and kept. A marker file next to the conversation.
    static string MuteFile(string peer) => Path.ChangeExtension(PathFor(peer), ".mute");
    public static bool Muted(string peer) { try { return File.Exists(MuteFile(peer)); } catch { return false; } }
    public static void SetMuted(string peer, bool on) { try { if (on) { Directory.CreateDirectory(Dir); File.WriteAllText(MuteFile(peer), "1"); } else File.Delete(MuteFile(peer)); } catch { } }

    /// Clear chat (Phase 5): every message of this conversation is erased from THIS laptop (the other device keeps its own copy). Messages that were not sent yet are erased too.
    public static void Clear(string peer) { lock (gate) { try { File.Delete(PathFor(peer)); } catch { } } }

    /// a removed device: its messages, disappearing-messages setting and mute marker
    public static void Forget(string peer) { Clear(peer); try { File.Delete(TimerFile(peer)); } catch { } SetMuted(peer, false); }

    static void Expire(string peer, List<ChatMsg> list)
    {
        var now = Ms(); var changed = false;
        for (int i = 0; i < list.Count; i++)
        {
            var m = list[i];
            if (m.Ttl <= 0 || m.Text.Length == 0) continue;
            // never delivered: erased after the 24 hour retry window plus its own time
            var due = m.Expires > 0 ? m.Expires : m.Mine ? m.Ts + 86_400_000 + m.Ttl * 1000 : 0;
            if (due == 0) continue;
            var clockSetBack = m.Expires > 0 && m.Expires - now > m.Ttl * 1000 + 60_000;   // more time left than it ever had
            if (due <= now || clockSetBack) { list[i] = m with { Text = "", View = m.View == 1 ? 3 : m.View }; changed = true; }
            else nextDue = Math.Min(nextDue, due);
        }
        if (changed) try { Store(peer, list); } catch { nextDue = 0; }
    }

    /// erases what is due; returns the devices whose messages changed
    public static List<string> Sweep()
    {
        var hit = new List<string>();
        lock (gate)
        {
            var now = Ms();
            if (now < lastSweep - 60_000) nextDue = 0;   // the clock was set back: check again
            lastSweep = now;
            if (now < nextDue || !Directory.Exists(Dir)) return hit;
            nextDue = long.MaxValue;
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
            {
                var peer = Path.GetFileNameWithoutExtension(f);
                var due = File.GetLastWriteTimeUtc(f);
                try { Load(peer); } catch { }
                if (File.Exists(f) && File.GetLastWriteTimeUtc(f) != due) hit.Add(peer);
            }
        }
        return hit;
    }

    static List<ChatMsg> Load(string peer)
    {
        var f = PathFor(peer);
        try
        {
            var json = ChatVault.ReadText(f, "dm", Path.GetFileNameWithoutExtension(f), out var legacy);
            if (json == null) return new();
            var list = JsonSerializer.Deserialize<List<ChatMsg>>(json, J) ?? new();
            if (legacy) { try { Store(peer, list); } catch { } }   // a plain-text file from an earlier version is saved again, sealed (same messages, nothing dropped)
            Expire(peer, list);
            return list;
        }
        catch (ChatVaultLockedException) { return new(); }   // locked: nothing is shown and nothing is written (Store throws), the file stays as it is
        catch
        {
            try { File.Move(f, f + ".bad", true); } catch { }   // keep an unreadable or changed file, never delete it
            return new();
        }
    }

    static void Store(string peer, List<ChatMsg> list)
    {
        var f = PathFor(peer);
        ChatVault.WriteText(f, "dm", Path.GetFileNameWithoutExtension(f), JsonSerializer.Serialize(list, J));   // sealed, written through a temporary file
    }

    static List<ChatMsg> Sorted(List<ChatMsg> l) => l.OrderBy(m => m.Ts).ThenBy(m => m.Seq).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();

    public const long OneViewSeconds = 7 * 86_400;   // an unopened one-view message is erased after 7 days (counted from delivery / arrival)

    // a one-view note (opened or expired) has no text but stays in the list, so the conversation does not show a hole
    public static List<ChatMsg> History(string peer) { lock (gate) return Sorted(Load(peer)).Where(m => m.Text.Length > 0 || m.View >= 2).ToList(); }
    public static ChatMsg? Find(string peer, string id) { lock (gate) return Load(peer).FirstOrDefault(m => m.Id == id); }

    /// messages this laptop sent that were never confirmed: older than 10 seconds (a normal confirmation takes milliseconds) and younger than 24 hours
    public static List<ChatMsg> Pending(string peer)
    {
        lock (gate)
        {
            var now = Ms();
            return Sorted(Load(peer)).Where(m => m.Mine && m.Text.Length > 0 && m.Status != "delivered" && now - m.Ts > 10_000 && now - m.Ts < 86_400_000).ToList();
        }
    }

    /// Phase 11: what goes out the moment a session is ready. Messages that failed to send (any age under 24 hours) and the IDs in [also] (written to a connection that has since closed and never confirmed) do not wait
    /// until they are 10 seconds old. A message that is being sent right now ("sending") is not in it, so this path never sends one twice. Oldest first: the order stays. The same ID makes a repeat harmless.
    public static List<ChatMsg> PendingNow(string peer, ICollection<string>? also = null)
    {
        lock (gate)
        {
            var now = Ms();
            return Sorted(Load(peer)).Where(m => m.Mine && m.Text.Length > 0 && m.Status != "delivered" && now - m.Ts < 86_400_000 && (now - m.Ts > 10_000 || m.Status == "failed" || (also != null && also.Contains(m.Id)))).ToList();
        }
    }

    /// one-view messages opened on this laptop whose sender was not told yet
    public static List<string> PendingSeen(string peer) { lock (gate) return Load(peer).Where(m => !m.Mine && m.View == 2 && m.Status == "viewed").Select(m => m.Id).ToList(); }

    public static List<string> PeersWithPending()
    {
        try
        {
            if (!Directory.Exists(Dir)) return new();
            return Directory.GetFiles(Dir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Where(id => Pending(id).Count > 0 || PendingSeen(id).Count > 0).Union(ChatGroupStore.PendingPeers()).ToList();
        }
        catch { return new(); }
    }

    public static ChatMsg AddMine(string peer, string text)
    {
        lock (gate)
        {
            var list = Load(peer);
            var m = new ChatMsg(ChatId.B64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)), true, Ms(), list.Where(x => x.Mine).Select(x => x.Seq).DefaultIfEmpty(0).Max() + 1, text, "sending", Timer(peer));
            list.Add(m);
            if (list.Count > MaxPerChat) list = Sorted(list).TakeLast(MaxPerChat).ToList();
            Store(peer, list);
            if (m.Ttl > 0) nextDue = 0;
            return m;
        }
    }

    /// a one-view message to send: it never uses the disappearing timer, it has its own rule (see ChatMsg)
    public static ChatMsg AddMineOneView(string peer, string text)
    {
        lock (gate)
        {
            var list = Load(peer);
            var m = new ChatMsg(ChatId.B64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)), true, Ms(), list.Where(x => x.Mine).Select(x => x.Seq).DefaultIfEmpty(0).Max() + 1, text, "sending", OneViewSeconds, 0, 1);
            list.Add(m);
            if (list.Count > MaxPerChat) list = Sorted(list).TakeLast(MaxPerChat).ToList();
            Store(peer, list);
            nextDue = 0;
            return m;
        }
    }

    /// false when this message ID was stored before (a repeat is never shown twice, and a message that was opened or erased never comes back)
    public static bool AddIncoming(string peer, ChatMsg m)
    {
        lock (gate)
        {
            var list = Load(peer);
            if (list.Any(x => x.Id == m.Id)) return false;
            if (m.View != 0) m = m with { View = 1, Ttl = OneViewSeconds };   // the lifetime of an unopened one-view message is decided HERE, never by the sender
            if (m.Ttl <= 0) m = m with { Ttl = 300 };   // every received message disappears
            list.Add(m with { Mine = false, Ts = Math.Min(m.Ts, Ms() + 300_000), Status = "received", Expires = m.Ttl > 0 ? Ms() + m.Ttl * 1000 : 0 });   // counted from arrival; a repeat never restarts it   // a time far in the future cannot pin a message to the end
            if (list.Count > MaxPerChat) list = Sorted(list).TakeLast(MaxPerChat).ToList();
            Store(peer, list);
            if (m.Ttl > 0) nextDue = 0;
            return true;
        }
    }

    /// Opens a one-view message ONCE: the text is erased from the stored conversation (and saved that way) BEFORE it is returned. null = it cannot be opened
    /// (not a received one-view message, already opened, expired, or the history is locked and nothing could be saved: then nothing is lost).
    public static string? Consume(string peer, string id)
    {
        lock (gate)
        {
            try
            {
                var list = Load(peer);
                var i = list.FindIndex(m => m.Id == id && !m.Mine && m.View == 1 && m.Text.Length > 0);
                if (i < 0) return null;
                var text = list[i].Text;
                list[i] = list[i] with { Text = "", View = 2, Status = "viewed", Ttl = 0, Expires = 0 };
                Store(peer, list);   // throws when it cannot be saved: the message then stays unopened
                return text;
            }
            catch { return null; }
        }
    }

    /// the other device opened a one-view message that this laptop sent: the stored copy is erased here too
    public static bool OpenedBySender(string peer, string id)
    {
        lock (gate)
        {
            var list = Load(peer);
            var i = list.FindIndex(m => m.Id == id && m.Mine && m.View == 1);
            if (i < 0) return false;
            list[i] = list[i] with { Text = "", View = 2, Ttl = 0, Expires = 0, Status = "delivered" };
            Store(peer, list);
            return true;
        }
    }

    /// the sender confirmed that it knows the message was opened
    public static void SeenConfirmed(string peer, string id)
    {
        lock (gate)
        {
            var list = Load(peer);
            var i = list.FindIndex(m => m.Id == id && !m.Mine && m.View == 2 && m.Status == "viewed");
            if (i < 0) return;
            list[i] = list[i] with { Status = "received" };
            Store(peer, list);
        }
    }

    /// only messages that this laptop sent; "delivered" is never taken back
    public static void SetStatus(string peer, string id, string status)
    {
        lock (gate)
        {
            var list = Load(peer);
            var i = list.FindIndex(m => m.Id == id && m.Mine);
            if (i < 0 || list[i].Status == "delivered" || list[i].Status == status) return;
            list[i] = list[i] with { Status = status };
            if (status == "delivered" && list[i].Ttl > 0) { list[i] = list[i] with { Expires = Ms() + list[i].Ttl * 1000 }; nextDue = 0; }
            Store(peer, list);
        }
    }
}

// Where a paired device was last reached (private addresses only), newest first, at most 3. Learned when pairing finishes and when the device connects.
public static class ChatPeers
{
    static readonly object gate = new();
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "peers.json");

    static Dictionary<string, List<string>> Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { return new(); }
    }

    public static List<string> Ips(string id) { lock (gate) return Load().TryGetValue(id, out var l) ? l : new(); }

    public static void Note(string id, IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (!ChatPairNet.IsPrivate(ip)) return;
        try
        {
            lock (gate)
            {
                var all = Load(); var s = ip.ToString();
                all[id] = new[] { s }.Concat((all.TryGetValue(id, out var old) ? old : new()).Where(x => x != s)).Take(3).ToList();
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(all));
                File.Move(tmp, FilePath, true);
            }
        }
        catch { }
    }

    /// typed by the person (when the device was never reached yet or its address changed)
    public static void Set(string id, string text)
    {
        if (!IPAddress.TryParse(text.Trim(), out var ip) || !ChatPairNet.IsPrivate(ip)) throw new InvalidOperationException("Enter a private address, for example 192.168.1.20.");
        Note(id, ip);
    }
}
