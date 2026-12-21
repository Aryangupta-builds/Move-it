using System.Net;

namespace MoveIt;

// Local Chat engine, Phase 11: the live link of a conversation, the one-tap swap between Local and Global, the return to Local, and the local notes about a change.
// Policy and numbers: ChatTransportPolicy (pure, tested). The Android twin is in ChatEngine.kt. Nothing here changes the wire format: a swap is a second normal session (the same signed
// handshake, new keys) that takes over from the first one. Rules that stay as they were:
//  - Global is used only while remote access is ON and the device is allowed (ChatRemote.Allows). The mode (Local / Global / Auto) is a preference: it never arms anything.
//  - "Connected" is shown only when an authenticated session exists. During a swap the old session keeps carrying messages until the new one is ready (make before break).
//  - A message written to a session that ends before its confirmation is sent again at once on the next one, in the same order, with the same ID: the other device ignores a repeat.
//  - The notes ("Switched to Global") are kept in memory for this run only and are never sent to the other device.
public static partial class ChatEngine
{
    static readonly Dictionary<string, ChatTransportKind> switching = new();     // a swap is in progress (peer -> where it is going)
    static readonly Dictionary<string, int> dialing = new();                     // a connect is in progress (peer -> how many)
    static readonly Dictionary<string, ChatTransportKind> lastKind = new();      // the transport of the previous session of a device (for the note)
    static readonly Dictionary<string, List<(long Ts, string Text)>> notes = new();
    static readonly Dictionary<string, (string Peer, Session S)> inflight = new();   // message ID -> the session it was written to, until its confirmation arrives
    static readonly Dictionary<string, HashSet<string>> resend = new();          // peer -> IDs that were left on a closed session
    static readonly HashSet<string> probing = new();
    static readonly Dictionary<string, long> probeAt = new();
    static int netChanged;

    // ---- what the UI shows ----

    /// which transport the live chat with [peer] runs on (None = not connected)
    public static ChatTransportKind TransportOf(string peer) { lock (gate) return sessions.TryGetValue(peer, out var s) && !s.Dead ? s.Kind : ChatTransportKind.None; }

    /// a connect to [peer] is running right now (shows "Connecting...")
    public static bool IsConnecting(string peer) { lock (dialing) return dialing.ContainsKey(peer); }

    /// None, or where a swap for [peer] is going
    public static ChatTransportKind SwitchingTo(string peer) { lock (switching) return switching.TryGetValue(peer, out var k) ? k : ChatTransportKind.None; }

    /// the text of the mode pill: "Local · Wi-Fi", "Global · via relay", "Connecting...", "Offline", "Switching to Global...". Never "connected" without an authenticated session.
    public static string LinkText(string peer)
    {
        var sw = SwitchingTo(peer);
        if (sw != ChatTransportKind.None) return ChatTransportPolicy.SwitchText(sw);
        Session? s; lock (gate) sessions.TryGetValue(peer, out s);
        if (s == null || s.Dead) return ChatTransportPolicy.StatusText(false, IsConnecting(peer), ChatTransportKind.None, "", false);
        return ChatTransportPolicy.StatusText(true, false, s.Kind, ChatNet.Label(s.Link), s.Relayed);
    }

    /// why the chat with [peer] is not on Global right now, in plain words
    public static string QueuedReason(string peer)
    {
        var addr = ChatRemote.Endpoint(peer) ?? "";
        return ChatTransportPolicy.QueuedReason(ChatRemote.Enabled, ChatRemote.Allows(peer), false, addr.Length > 0 || ChatRemote.Relay.Length > 0);
    }

    /// the local notes of one conversation ("Switched to Global"), oldest first. Never sent to the other device.
    public static List<(long Ts, string Text)> TransportNotes(string peer) { lock (notes) return notes.TryGetValue(peer, out var l) ? l.ToList() : new(); }

    // ---- bookkeeping ----

    static void Dial(string peer, int d) { lock (dialing) { var n = (dialing.TryGetValue(peer, out var o) ? o : 0) + d; if (n <= 0) dialing.Remove(peer); else dialing[peer] = n; } }

    static bool FirstTry(string peer)
    {
        lock (warm) { if (warm.ContainsKey(peer)) return false; }
        lock (backoff) { if (backoff.ContainsKey(peer)) return false; }
        return true;
    }

    // a new session: when its transport differs from the one before (Local <-> Global) a note is added to the conversation, and the transport that won is remembered (sealed, by ChatRemote)
    static void NoteKind(string peer, ChatTransportKind now)
    {
        ChatTransportKind before;
        lock (notes) { lastKind.TryGetValue(peer, out before); lastKind[peer] = now; }
        lock (lastTransport) lastTransport[peer] = now;
        try { ChatRemote.NoteTransport(peer, now); } catch { }
        var text = ChatTransportPolicy.ChangeNote(before, now);
        if (text == null) return;
        lock (notes) { if (!notes.TryGetValue(peer, out var l)) notes[peer] = l = new(); l.Add((NowMs(), text)); if (l.Count > 30) l.RemoveAt(0); }
        Changed?.Invoke(peer);
    }

    static void Track(string id, string peer, Session s) { lock (inflight) { if (inflight.Count > 500) inflight.Clear(); inflight[id] = (peer, s); } }
    static void Untrack(string id) { lock (inflight) inflight.Remove(id); }

    // a session ended: what was written to it and never confirmed goes into the "send again at once" set of its device
    static void Orphan(Session s)
    {
        List<(string Id, string Peer)> mine;
        lock (inflight)
        {
            mine = inflight.Where(kv => ReferenceEquals(kv.Value.S, s)).Select(kv => (kv.Key, kv.Value.Peer)).ToList();
            foreach (var m in mine) inflight.Remove(m.Id);
        }
        foreach (var (id, peer) in mine) lock (resend) { if (!resend.TryGetValue(peer, out var set)) resend[peer] = set = new(); set.Add(id); }
    }

    static string[] TakeResend(string peer) { lock (resend) { return resend.Remove(peer, out var set) ? set.ToArray() : Array.Empty<string>(); } }

    // ---- the one-tap swap ----

    /// Local <-> Global for one conversation. null = done, otherwise a readable reason (the chat stays on what it had and the mode goes back).
    /// Global must be armed and the device allowed first (ChatRemote.GoGlobal): a swap never arms anything. Auto only sets the preference.
    /// Make before break: the new session is opened first and takes over; messages written to the old one that were not confirmed go out again on the new one at once.
    public static async Task<string?> SwapTo(string peer, ChatLinkMode to)
    {
        if (to == ChatLinkMode.Auto) { ChatRemote.SetMode(peer, ChatLinkMode.Auto); WarmReset(); Prewarm(peer); return null; }
        var want = to == ChatLinkMode.Local ? ChatTransportKind.Local : ChatTransportKind.Remote;
        lock (switching) { if (switching.ContainsKey(peer)) return null; switching[peer] = want; }
        Presence?.Invoke(peer);
        var before = ChatRemote.ModeOf(peer);
        try
        {
            if (to == ChatLinkMode.Global && !ChatRemote.Allows(peer)) return "Global is off for this device. Turn it on first.";
            ChatRemote.SetMode(peer, to);
            var live = TransportOf(peer);
            if (to == ChatLinkMode.Local ? live == ChatTransportKind.Local : ChatTransportPolicy.IsGlobal(live)) return null;   // already there
            Session n;
            // The goal makes Connect dial ONLY the requested side: GlobalOnly never dials Local (even if Local won last time), LocalOnly never dials Remote or Relay.
            // So a session of the wrong kind cannot be created, and closing a "wrong" session (which the peer may already have adopted as its live one) never happens.
            try { n = await Connect(peer, default, to == ChatLinkMode.Local ? ChatConnectGoal.LocalOnly : ChatConnectGoal.GlobalOnly); }
            catch (Exception ex) { ChatRemote.SetMode(peer, before); return Friendly(ex) + (to == ChatLinkMode.Local ? " Staying on Global." : " Staying on Local."); }
            var got = n.Kind;
            if (to == ChatLinkMode.Local ? got != ChatTransportKind.Local : !ChatTransportPolicy.IsGlobal(got))   // cannot happen with a forced plan; kept as a guard
            {
                n.Close(); ChatRemote.SetMode(peer, before);
                return to == ChatLinkMode.Local ? "Could not reach the device on the local network. Staying on Global." : "Could not reach the device over Global. Staying on Local.";
            }
            if (!await ReplaceSession(peer, n)) { n.Close(); ChatRemote.SetMode(peer, before); return "The connection changed. Try again."; }   // the old session is closed (and a file interrupted) only inside ReplaceSession, after this one is authenticated
            return null;
        }
        finally { lock (switching) switching.Remove(peer); Presence?.Invoke(peer); Changed?.Invoke(peer); }
    }

    // the new session takes over from the old one: registered and started first, the old one closed after
    static async Task<bool> ReplaceSession(string peer, Session n)
    {
        Session? old;
        lock (gate)
        {
            if (cts == null) return false;   // the chat was stopped meanwhile
            sessions.TryGetValue(peer, out old);
            if (old == null && sessions.Count >= MaxSessions) return false;
            sessions[peer] = n;
        }
        try { await Send(n, new { t = "caps", f = Caps }); } catch { }   // the first frame we send, as in GetSession
        _ = Task.Run(() => Loop(n));
        _ = Task.Run(() => ChatHost.OnSession(peer));
        if (old != null) { Orphan(old); old.Close(); FilesInterrupted(peer); }   // a file in flight on the old session is interrupted, as after any reconnect
        NoteKind(peer, n.Kind);
        Changed?.Invoke(peer); Presence?.Invoke(peer);
        _ = Task.Run(() => FlushPeer(peer, true));
        return true;
    }

    // ---- Local first: while on a Global link, look for the Local path again ----

    // page open only (nothing is probed in the background): every ReturnProbeMs and at once after a network change. Only mode Auto or Local goes back; Global stays Global.
    static void ProbeTick()
    {
        var just = Interlocked.Exchange(ref netChanged, 0) != 0;
        CancellationToken tok; lock (gate) { if (!pageOpen || warmCts == null) return; tok = warmCts.Token; }
        List<(string Peer, ChatTransportKind Kind)> list;
        lock (gate) list = sessions.Values.Where(x => !x.Dead && ChatTransportPolicy.IsGlobal(x.Kind)).Select(x => (x.Peer, x.Kind)).ToList();
        var now = Environment.TickCount64;
        foreach (var (peer, kind) in list)
        {
            if (SwitchingTo(peer) != ChatTransportKind.None) continue;
            long last; lock (probing) probeAt.TryGetValue(peer, out last);
            if (!ChatTransportPolicy.ShouldProbeLocal(ChatRemote.ModeOf(peer), kind, now - last, just)) continue;
            lock (probing) { if (!probing.Add(peer)) continue; probeAt[peer] = now; }
            var p = peer;
            _ = Task.Run(() => ProbeLocal(p, tok));
        }
    }

    static async Task ProbeLocal(string peer, CancellationToken ct)
    {
        try
        {
            var dev = ChatDevices.Get(peer);
            string? devKey = dev is { Approved: true } ? dev.PublicKey : null;
            if (devKey == null) return;
            var ips = ChatNet.Order(ChatPeers.Ips(peer)).Select(x => IPAddress.TryParse(x, out var ip) && ChatPairNet.IsPrivate(ip) ? ip : null).OfType<IPAddress>().ToList();
            if (ips.Count == 0) return;
            using var all = CancellationTokenSource.CreateLinkedTokenSource(ct); all.CancelAfter(ChatTransportPolicy.ConnectCapMs);
            var w = await ConnectFirst(ips, Port, ChatTransportPolicy.LocalConnectMs, 100, all.Token);
            if (w == null) return;
            var s = await HandshakeClient(peer, devKey, w.Value.C, null, w.Value.Ip, all.Token);   // fully authenticated, or it throws
            var still = ChatTransportPolicy.IsGlobal(TransportOf(peer)) && SwitchingTo(peer) == ChatTransportKind.None && ChatRemote.ModeOf(peer) != ChatLinkMode.Global;
            if (still && await ReplaceSession(peer, s)) return;
            s.Close();
        }
        catch { }
        finally { lock (probing) probing.Remove(peer); }
    }
}
