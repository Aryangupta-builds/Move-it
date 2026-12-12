using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MoveIt;

// Local Chat servers, WHO HOSTS (Windows). Same behaviour and same frames as ChatHost.kt / ChatGroupPush.kt on Android.
//   - the host is the device every member sends group messages to. Until a host change it is the owner (admin).
//   - the host can HAND hosting to another device that may host; an administrator can TAKE OVER when the host is silent.
//   - a change is a signed HostNote ("hnote"), checked against the owner's signed group state. A changed member list travels as "gstate".
// A device of a server that is not paired here may connect when one of the two may host; such a connection carries only group frames.
public static class ChatHost
{
    static readonly object gate = new();
    static readonly Dictionary<string, HostTracker> trackers = new();
    static readonly Dictionary<string, long> lastLease = new(), lastTry = new(), dialed = new();
    static readonly Dictionary<string, long> sentState = new();   // "group|device" -> version already sent
    static long lastTick;

    static long Now() => Environment.TickCount64;
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "hosts.json");

    static HostTracker Tracker(ChatGroup g)
    {
        lock (gate)
        {
            if (trackers.TryGetValue(g.Id, out var t)) return t;
            t = new HostTracker(Now());
            var saved = LoadNote(g.Id);
            if (saved != null && ChatFailover.Check(g, saved) == null && saved.HostNo > (g.Server?.HostNo ?? 1)) t.Made(saved, Now());
            trackers[g.Id] = t;
            return t;
        }
    }

    public static string HubOf(ChatGroup g)
    {
        if (g.Server == null) return g.OwnerId;
        var id = Tracker(g).Current(g).Id;
        return ChatFailover.Rank(g, id) >= 0 ? id : g.OwnerId;
    }

    public static string? ServerPeerKey(string id)
    {
        var me = ChatId.DeviceId();
        if (string.IsNullOrEmpty(id) || id == me) return null;
        try
        {
            foreach (var g in ChatGroups.All())
            {
                if (g.Server == null || g.Revoked.Contains(id) || GroupRules.Find(g, me) == null) continue;
                var theirs = GroupRules.Find(g, id);
                if (theirs == null || (ChatFailover.Rank(g, id) < 0 && ChatFailover.Rank(g, me) < 0) || !ChatGroups.Intact(g)) continue;
                return theirs.PublicKey;
            }
        }
        catch { }
        return null;
    }

    public static string? CannotMove(ChatGroup g)
    {
        if (g.Server == null) return "This group is not a server.";
        if (ChatFailover.Order(g).Count < 2) return "Make a member an administrator first. Only the admin and the administrators can host.";
        return null;
    }

    // ---- notes ----

    static JsonObject NoteJson(HostNote n) => new() { ["k"] = n.Kind, ["g"] = n.GroupId, ["no"] = n.HostNo, ["host"] = n.HostId, ["by"] = n.ById, ["ver"] = n.StateVersion, ["seq"] = n.Seq, ["sig"] = n.Signature };

    static HostNote? NoteFrom(JsonElement o)
    {
        try
        {
            string S(string k) => o.GetProperty(k).GetString() ?? "";
            long L(string k) => o.GetProperty(k).GetInt64();
            var n = new HostNote(S("k"), S("g"), L("no"), S("host"), S("by"), L("ver"), L("seq"), S("sig"));
            return n.Kind.Length is 0 or > 16 || n.GroupId.Length is 0 or > 64 || n.HostId.Length is 0 or > 64 || n.ById.Length is 0 or > 64 || n.Signature.Length is 0 or > 200 || n.HostNo < 1 || n.StateVersion < 0 || n.Seq < 0 ? null : n;
        }
        catch { return null; }
    }

    static JsonObject LoadAll()
    {
        try { return JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? new JsonObject(); }
        catch { return new JsonObject(); }
    }

    static void SaveNote(HostNote n)
    {
        lock (gate)
        {
            try
            {
                var all = LoadAll(); all[n.GroupId] = NoteJson(n);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath + ".tmp", all.ToJsonString());
                File.Move(FilePath + ".tmp", FilePath, true);
            }
            catch { }
        }
    }

    static HostNote? LoadNote(string gid)
    {
        lock (gate)
        {
            var o = LoadAll()[gid];
            if (o == null) return null;
            using var d = JsonDocument.Parse(o.ToJsonString());
            return NoteFrom(d.RootElement);
        }
    }

    static JsonArray IpArray(IEnumerable<string> ips) => new(ips.Take(3).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());

    static JsonObject Frame(ChatGroup g, HostNote n, bool roster)
    {
        var me = ChatId.DeviceId();
        var o = new JsonObject { ["t"] = "hnote", ["n"] = NoteJson(n), ["ips"] = IpArray(n.HostId == me ? ChatPairNet.LanIps() : ChatPeers.Ips(n.HostId)) };
        if (roster)
        {
            var r = new JsonObject();
            foreach (var m in g.Members)
                if (m.Id != me && m.Id != n.HostId && ChatPeers.Ips(m.Id) is { Count: > 0 } l) r[m.Id] = IpArray(l);
            o["roster"] = r;
        }
        return o;
    }

    static void TakeIps(string id, JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Array) return;
        foreach (var x in a.EnumerateArray().Take(3))
            if (x.ValueKind == JsonValueKind.String && IPAddress.TryParse(x.GetString(), out var ip)) ChatPeers.Note(id, ip);   // private addresses only; the handshake proves the key
    }

    static void TakeRoster(ChatGroup g, JsonElement frame)
    {
        if (!frame.TryGetProperty("roster", out var ro) || ro.ValueKind != JsonValueKind.Object) return;
        foreach (var p in ro.EnumerateObject().Take(50))
            if (p.Name != ChatId.DeviceId() && GroupRules.Find(g, p.Name) != null) TakeIps(p.Name, p.Value);
    }

    // ---- receiving ----

    public static void Receive(string from, JsonElement r)
    {
        try
        {
            if (!r.TryGetProperty("n", out var ne) || NoteFrom(ne) is not { } n) return;
            var g = ChatGroups.Get(n.GroupId); var me = ChatId.DeviceId();
            if (g?.Server == null || !ChatGroups.Intact(g) || GroupRules.Find(g, me) == null || GroupRules.Find(g, from) == null) return;
            var res = Tracker(g).Offer(g, n, Now(), me);
            if (res != HostOffer.NewHost && res != HostOffer.Refreshed) return;
            if (r.TryGetProperty("ips", out var ips)) TakeIps(n.HostId, ips);
            if (from == n.HostId && ChatFailover.Rank(g, me) >= 0) TakeRoster(g, r);
            if (res == HostOffer.Refreshed) return;
            SaveNote(n);
            if (n.HostId == me)
            {
                if (!ChatEngine.BackgroundActive) ChatEngine.StartBackground(0, out _);
                TakeRoster(g, r);
            }
            ChatEngine.GroupChanged(g.Id);
            _ = Task.Run(async () =>
            {
                if (n.HostId == me) { foreach (var m in g.Members) if (m.Id != me && m.Id != from) await ChatEngine.SendFrame(m.Id, Frame(g, n, false)); }
                else foreach (var p in ChatEngine.ConnectedPeers()) if (p != from && p != me && GroupRules.Find(g, p) != null) await ChatEngine.SendOpen(p, Frame(g, n, false));
            });
        }
        catch { }
    }

    /// a session with [peer] started: the member list first, then who the host is
    public static async Task OnSession(string peer)
    {
        try
        {
            lock (gate) foreach (var k in sentState.Keys.Where(k => k.EndsWith("|" + peer)).ToList()) sentState.Remove(k);
            await PushStates();
            var me = ChatId.DeviceId();
            foreach (var g in ChatGroups.All())
            {
                if (g.Server == null || GroupRules.Find(g, me) == null || GroupRules.Find(g, peer) == null || !ChatGroups.Intact(g)) continue;
                var n = LoadNote(g.Id);
                if (n == null || n.HostId != HubOf(g) || n.HostNo < g.Server.HostNo || ChatFailover.Check(g, n) != null) continue;
                await ChatEngine.SendOpen(peer, Frame(g, n, false));
            }
        }
        catch { }
    }

    // ---- member list ----

    static async Task PushStates()
    {
        var me = ChatId.DeviceId();
        var open = ChatEngine.ConnectedPeers();
        int frames = 0, dials = 0;
        foreach (var g in ChatGroups.All())
        {
            if ((g.OwnerId != me && GroupRules.Find(g, me) == null) || !ChatGroups.Intact(g)) continue;
            var targets = g.Members.Select(m => m.Id).Where(id => id != me);
            if (g.OwnerId == me) targets = targets.Concat(g.Revoked);
            foreach (var p in targets.ToList())
            {
                var key = g.Id + "|" + p;
                lock (gate) if (sentState.TryGetValue(key, out var v) && v == g.Version) continue;
                var frame = new JsonObject { ["t"] = "gstate", ["group"] = JsonNode.Parse(ChatGroups.ToJson(g)) };
                if (open.Contains(p))
                {
                    if (frames < 8 && await ChatEngine.SendOpen(p, frame)) { frames++; lock (gate) sentState[key] = g.Version; }
                }
                else if (g.OwnerId == me && dials < 4)
                {
                    lock (gate) { if (dialed.TryGetValue(p, out var last) && Now() - last < 60_000) continue; dialed[p] = Now(); }
                    dials++;
                    _ = Task.Run(() => ChatEngine.SendFrame(p, frame));
                }
            }
        }
    }

    public static void ReceiveState(JsonElement r)
    {
        try
        {
            if (!r.TryGetProperty("group", out var ge) || ge.ValueKind != JsonValueKind.Object) return;
            var g = ChatGroups.FromJson(ge.GetRawText());
            if (g == null || g.OwnerId == ChatId.DeviceId() || ChatGroups.Get(g.Id) == null) return;   // only updates a group this laptop already has
            if (ChatGroups.Apply(g, out _) == GroupUpdate.AlreadyCurrent) return;
            ChatEngine.GroupChanged(g.Id);
            ChatEngine.ServerLinksChanged();
        }
        catch { }
    }

    // ---- every few seconds, from the engine ----

    public static async Task Tick()
    {
        try
        {
            var me = ChatId.DeviceId(); var at = Now();
            lock (gate)
            {
                if (lastTick != 0 && at - lastTick > 45_000) foreach (var t in trackers.Values) t.Grace(at);   // after sleep, silence proves nothing
                lastTick = at;
            }
            await PushStates();
            foreach (var g in ChatGroups.All())
            {
                if (g.Server == null || ChatFailover.Rank(g, me) < 0 || !ChatGroups.Intact(g)) continue;
                if (HubOf(g) != me) { AutoClaim(g, me); continue; }
                long last; lock (gate) last = lastLease.GetValueOrDefault(g.Id);
                if (!HostTracker.LeaseDue(last, Now())) continue;
                lock (gate) lastLease[g.Id] = Now();
                var tr = Tracker(g);
                var n = ChatFailover.Make(ChatFailover.Lease, g, tr.Current(g).No, me, tr.NextSeq(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                if (n == null) continue;
                tr.Made(n, Now());
                foreach (var m in g.Members) if (m.Id != me) await ChatEngine.SendOpen(m.Id, Frame(g, n, ChatFailover.Rank(g, m.Id) >= 0));
            }
        }
        catch { }
    }

    static void AutoClaim(ChatGroup g, string me)
    {
        if (ChatFailover.Rank(g, me) < 1 || CannotMove(g) != null) return;
        var tr = Tracker(g);
        if (tr.ClaimNo(g, me, Now(), false) == 0) return;
        lock (gate) { if (lastTry.TryGetValue(g.Id, out var last) && Now() - last < 30_000) return; lastTry[g.Id] = Now(); }
        var host = tr.Current(g).Id;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await ChatEngine.SendFrame(host, new JsonObject { ["t"] = "ping" })) { tr.Grace(Now()); return; }
                var reached = false;
                foreach (var m in g.Members)
                    if (m.Id != me && m.Id != host && await ChatEngine.SendFrame(m.Id, new JsonObject { ["t"] = "ping" })) { reached = true; break; }
                if (!reached || tr.Current(g).Id != host || tr.ClaimNo(g, me, Now(), false) == 0) return;   // this laptop may be the one that is offline
                TakeOver(g.Id);
            }
            catch { }
        });
    }

    // ---- changing host ----

    public static string? Handover(string gid, string toId)
    {
        var g = ChatGroups.Get(gid); var me = ChatId.DeviceId();
        if (g == null) return "The server is not on this laptop any more.";
        if (CannotMove(g) is { } why) return why;
        if (!ChatGroups.Intact(g)) return "The group is locked.";
        var tr = Tracker(g);
        var (no, host) = tr.Current(g);
        if (host != me) return "Only the device that hosts the server now can hand hosting over.";
        if (toId == me || ChatFailover.Rank(g, toId) < 0) return "That device may not host this server.";
        return Change(g, tr, ChatFailover.Make(ChatFailover.Handover, g, no + 1, toId, tr.NextSeq(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())));
    }

    public static string? TakeOver(string gid)
    {
        var g = ChatGroups.Get(gid); var me = ChatId.DeviceId();
        if (g == null) return "The server is not on this laptop any more.";
        if (CannotMove(g) is { } why) return why;
        if (!ChatGroups.Intact(g)) return "The group is locked.";
        if (ChatFailover.Rank(g, me) < 0) return "Only the admin and the administrators can host this server.";
        var tr = Tracker(g);
        var (no, host) = tr.Current(g);
        if (host == me) return "This laptop already hosts the server.";
        if (tr.Heard(Now())) return "The host answered a moment ago. Ask it to hand hosting over, or try again in a minute if it is really gone.";
        return Change(g, tr, ChatFailover.Make(ChatFailover.Claim, g, no + 1, me, tr.NextSeq(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())));
    }

    static string? Change(ChatGroup g, HostTracker tr, HostNote? n)
    {
        if (n == null) return "The change could not be signed.";
        tr.Made(n, Now());
        SaveNote(n);
        ChatEngine.GroupChanged(g.Id);
        ChatEngine.ServerLinksChanged();
        var me = ChatId.DeviceId();
        _ = Task.Run(async () =>
        {
            if (n.HostId != me) await ChatEngine.SendFrame(n.HostId, Frame(g, n, true));
            foreach (var m in g.Members) if (m.Id != me && m.Id != n.HostId) _ = ChatEngine.SendFrame(m.Id, Frame(g, n, false));
        });
        return null;
    }
}
