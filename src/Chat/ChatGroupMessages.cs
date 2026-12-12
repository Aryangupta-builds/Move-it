using System.Text.Json;

namespace MoveIt;

// Local Chat, group messages stored on this laptop (Phase 3, part 2B): %LocalAppData%\MoveIt\chat\groups\<group id>.json. Saved sealed (ChatVault.cs), like the one-to-one history.
// [Sig] is the SENDER's signature over the message (see ChatEngine.GBytes): the owner forwards messages and cannot change or invent one. A message is identified by (From, Id).
// [To] = the devices THIS laptop still has to hand the message to (the owner for a member's own message; every other member for the owner's own or a forwarded message),
// [Acked] = the ones that confirmed. They drive "delivered to 2 of 3" and the automatic resend.
// [Rcpt] = signed delivery receipts (member ID -> its signature, see ChatEngine.GRBytes): on a message this laptop SENT they show which members got it; on a message the owner
// forwarded they wait to be passed on to the sender. [Fwd] = the receipts the owner already passed on.
// [Ep] / [Ct] (Phase 4): the key version and the ENCRYPTED text as it travels (nonce + ciphertext + tag, base64url). [Sig] covers [Ct], not the plain text. The owner hands [Ct] on unchanged.
// A message with Ep = 0 was saved before group encryption existed: it is only shown, never sent again.
// [View] (Phase 8C, one-view message in a group): 0 = a normal message. Received: 1 = not opened yet (the text is still stored), 2 = opened here (text erased), 3 = erased unopened after 7 days.
// Sent by this laptop: 1 = the text is kept only until every device in [To] confirmed it (at most 24 hours), then 2 = erased (only a note stays). Each member opens ITS OWN copy: the sender is not told who opened it.
// [Ttl] / [Exp] (Phase 8D, disappearing message in a group): Ttl = the timer the SENDER chose, in seconds (0 = none). It is signed and encrypted under the tag "tl<seconds>:" + the ID (frame "gtmsg"),
// so the owner that forwards a message cannot change it. [Exp] = when THIS device erases the text (milliseconds), counted from the time the message arrived here and checked against the group's timer policy
// HERE (GroupTtl.Effective), never decided by the sender. Sent by this laptop: the clock starts when everybody it was meant for confirmed it (at most 24 hours after sending). Erased = Text and Ct are emptied, a note stays.
// A one-view message is signed and encrypted under the tag "ov:" + its ID (a different frame type, "gvmsg"), so it can never be turned into a normal message. [Ct] of one is dropped as soon as nothing has to be passed on.
public sealed record GMsg(string Id, string From, bool Mine, long Ts, long At, long Seq, string Text, string Sig, List<string> To, List<string> Acked, Dictionary<string, string>? Rcpt = null, List<string>? Fwd = null, int Ep = 0, string? Ct = null, int View = 0, long Ttl = 0, long Exp = 0);

public static class ChatGroupStore
{
    const int Max = 2000;   // per group; the oldest are dropped (resource limit)
    static readonly object gate = new();
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "groups");
    static long Ms() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static string PathFor(string gid)
    {
        var safe = new string(gid.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_').ToArray());   // an ID can never point outside the folder
        if (safe.Length == 0 || safe.Length > 64) throw new InvalidOperationException("Not a valid group ID.");
        return Path.Combine(Dir, safe + ".json");
    }

    const long OneViewMs = 7L * 86_400_000, RelayMs = 86_400_000;

    /// one-view rules (see GMsg). Counted from the time the message ARRIVED here, decided here, never by the sender. A clock set back erases (it never extends). true = something changed.
    static bool Expire(List<GMsg> list)
    {
        var now = Ms(); var changed = false;
        for (int i = 0; i < list.Count; i++)
        {
            var m = list[i];
            var back = m.At - now > 300_000;
            if (m.View == 0)
            {
                if (m.Exp > 0 && (m.Text.Length > 0 || m.Ct != null))
                {
                    if (now >= m.Exp || back) { list[i] = m with { Text = "", Ct = null }; changed = true; }   // a clock set back erases, it never extends
                    else nextDue = Math.Min(nextDue, m.Exp);
                }
                continue;
            }
            var n = m;
            if (m.Mine) { if (m.View == 1 && (m.To.All(x => m.Acked.Contains(x)) || now - m.At >= RelayMs || back)) n = m with { Text = "", Ct = null, View = 2 }; }
            else
            {
                if (m.View == 1 && (now - m.At >= OneViewMs || back)) n = m with { Text = "", View = 3 };
                if (n.Ct != null && (n.To.All(x => n.Acked.Contains(x)) || now - n.At >= RelayMs || back)) n = n with { Ct = null };   // nothing left to pass on
            }
            if (!ReferenceEquals(n, m)) { list[i] = n; changed = true; }
        }
        return changed;
    }

    static long lastSweep, nextDue = long.MaxValue;   // nextDue: the earliest time a disappearing message is due (0 = look again now)

    // the timer chosen for NEW messages in a group (a file next to the history; a number of seconds, 0 = none)
    static string TimerFile(string gid) => Path.ChangeExtension(PathFor(gid), ".timer");
    public static long Timer(string gid) { try { return long.TryParse(File.ReadAllText(TimerFile(gid)), out var t) && GroupTtl.Known(t) && t > 0 ? t : 300; } catch { return 300; } }
    public static void SetTimer(string gid, long seconds) { Directory.CreateDirectory(Dir); File.WriteAllText(TimerFile(gid), seconds.ToString()); }

    /// erases what is due (about once a minute); returns the conversations ("g:" + group ID) that changed
    public static List<string> Sweep()
    {
        var hit = new List<string>();
        var now = Ms();
        if (now >= lastSweep && now - lastSweep < 60_000 && now < nextDue) return hit;
        lastSweep = now; nextDue = long.MaxValue;
        try
        {
            if (!Directory.Exists(Dir)) return hit;
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
            {
                var gid = Path.GetFileNameWithoutExtension(f);
                var before = File.GetLastWriteTimeUtc(f);
                lock (gate) { try { Load(gid); } catch { } }
                if (File.Exists(f) && File.GetLastWriteTimeUtc(f) != before) hit.Add("g:" + gid);
            }
        }
        catch { }
        return hit;
    }

    /// Opens a received one-view message ONCE: the text is erased from the stored conversation (and saved that way) BEFORE it is returned. null = it cannot be opened
    /// (not a received one-view message, already opened, erased, or nothing could be saved: then nothing is lost).
    public static string? Consume(string gid, string from, string id)
    {
        lock (gate)
        {
            try
            {
                var list = Load(gid);
                var i = list.FindIndex(m => m.From == from && m.Id == id && !m.Mine && m.View == 1 && m.Text.Length > 0);
                if (i < 0) return null;
                var text = list[i].Text;
                list[i] = list[i] with { Text = "", View = 2 };
                Expire(list);   // also drops the cipher text when nothing waits for it
                Store(gid, list);   // throws when it cannot be saved: the message then stays unopened
                return text;
            }
            catch { return null; }
        }
    }

    static List<GMsg> Load(string gid)
    {
        var f = PathFor(gid);
        try
        {
            var json = ChatVault.ReadText(f, "group", Path.GetFileNameWithoutExtension(f), out var legacy);
            if (json == null) return new();
            var list = JsonSerializer.Deserialize<List<GMsg>>(json, J) ?? new();
            if (legacy || Expire(list)) { try { Store(gid, list); } catch { } }   // plain text from an earlier version: saved again, sealed. Due one-view messages are erased
            return list;
        }
        catch (ChatVaultLockedException) { return new(); }   // locked: nothing is shown, nothing is written
        catch { try { File.Move(f, f + ".bad", true); } catch { } return new(); }   // an unreadable or changed file is kept, never deleted
    }

    static void Store(string gid, List<GMsg> list)
    {
        var f = PathFor(gid);
        ChatVault.WriteText(f, "group", Path.GetFileNameWithoutExtension(f), JsonSerializer.Serialize(list, J));
    }

    // a time in the future cannot pin a message to the end: the order uses the earlier of the sender's time and the time it arrived here
    static List<GMsg> Sorted(List<GMsg> l) => l.OrderBy(m => Math.Min(m.Ts, m.At)).ThenBy(m => m.Seq).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();

    public static List<GMsg> History(string gid) { lock (gate) return Sorted(Load(gid)); }
    public static GMsg? Find(string gid, string from, string id) { lock (gate) return Load(gid).FirstOrDefault(m => m.From == from && m.Id == id); }
    public static long NextSeq(string gid, string me) { lock (gate) return Load(gid).Where(m => m.From == me).Select(m => m.Seq).DefaultIfEmpty(0).Max() + 1; }

    /// false when (From, Id) was stored before: a repeat is never shown twice
    public static bool Add(string gid, GMsg m)
    {
        lock (gate)
        {
            var list = Load(gid);
            if (list.Any(x => x.From == m.From && x.Id == m.Id)) return false;
            list.Add(m);
            if (m.Exp > 0) nextDue = Math.Min(nextDue, m.Exp);
            if (list.Count > Max) list = Sorted(list).TakeLast(Max).ToList();
            Store(gid, list);
            return true;
        }
    }

    public static void Ack(string gid, string from, string id, string peer)
    {
        lock (gate)
        {
            var list = Load(gid);
            var i = list.FindIndex(m => m.From == from && m.Id == id);
            if (i < 0 || !list[i].To.Contains(peer) || list[i].Acked.Contains(peer)) return;   // only a device that was meant to get it
            list[i] = list[i] with { Acked = list[i].Acked.Append(peer).ToList() };
            var a = list[i];
            if (a.Mine && a.View == 0 && a.Ttl > 0 && a.Exp > 0 && a.To.All(x => a.Acked.Contains(x))) list[i] = a with { Exp = Math.Min(a.Exp, Ms() + a.Ttl * 1000) };   // everybody has it: the timer starts now
            Expire(list);   // a one-view message of ours is erased here as soon as everybody it was meant for has it
            Store(gid, list);
        }
    }

    /// a member's signed receipt (already checked by the caller). false when there was one already.
    public static bool AddReceipt(string gid, string from, string id, string by, string sig)
    {
        lock (gate)
        {
            var list = Load(gid);
            var i = list.FindIndex(m => m.From == from && m.Id == id);
            if (i < 0 || (list[i].Rcpt?.ContainsKey(by) ?? false)) return false;
            var r = new Dictionary<string, string>(list[i].Rcpt ?? new()) { [by] = sig };
            list[i] = list[i] with { Rcpt = r };
            Store(gid, list);
            return true;
        }
    }

    public static void MarkForwarded(string gid, string from, string id, string by)
    {
        lock (gate)
        {
            var list = Load(gid);
            var i = list.FindIndex(m => m.From == from && m.Id == id);
            if (i < 0 || (list[i].Fwd?.Contains(by) ?? false)) return;
            list[i] = list[i] with { Fwd = (list[i].Fwd ?? new()).Append(by).ToList() };
            Store(gid, list);
        }
    }

    static IEnumerable<string> Unforwarded(GMsg m, long now) =>
        !m.Mine && m.Rcpt != null && now - m.At < 86_400_000 ? m.Rcpt.Keys.Where(k => !(m.Fwd?.Contains(k) ?? false)) : Enumerable.Empty<string>();

    /// receipts this laptop (the owner) still has to pass on to [sender]
    public static List<(string Gid, GMsg Msg, string By)> PendingReceipts(string sender)
    {
        var res = new List<(string, GMsg, string)>();
        try
        {
            if (!Directory.Exists(Dir)) return res;
            var now = Ms();
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
            {
                var gid = Path.GetFileNameWithoutExtension(f);
                lock (gate) foreach (var m in Load(gid)) if (m.From == sender) foreach (var by in Unforwarded(m, now)) res.Add((gid, m, by));
            }
        }
        catch { }
        return res;
    }

    static bool Waiting(GMsg m, string peer, long now) => m.Ep > 0 && !string.IsNullOrEmpty(m.Ct) && m.To.Contains(peer) && !m.Acked.Contains(peer) && now - m.At > 10_000 && now - m.At < 86_400_000;

    /// messages this laptop still has to hand to [peer]: older than 10 seconds and younger than 24 hours
    public static List<(string Gid, GMsg Msg)> Pending(string peer)
    {
        var res = new List<(string, GMsg)>();
        try
        {
            if (!Directory.Exists(Dir)) return res;
            var now = Ms();
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
            {
                var gid = Path.GetFileNameWithoutExtension(f);
                lock (gate) foreach (var m in Sorted(Load(gid))) if (Waiting(m, peer, now)) res.Add((gid, m));
            }
        }
        catch { }
        return res;
    }

    public static List<string> PendingPeers()
    {
        var res = new HashSet<string>();
        try
        {
            if (!Directory.Exists(Dir)) return new();
            var now = Ms();
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
                lock (gate) foreach (var m in Load(Path.GetFileNameWithoutExtension(f)))
                {
                    foreach (var p in m.To) if (Waiting(m, p, now)) res.Add(p);
                    if (Unforwarded(m, now).Any()) res.Add(m.From);   // the sender still waits for receipts
                }
        }
        catch { }
        return res.ToList();
    }
}
