using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat engine (Phase 3 + Phase 4 task 1): messages between paired devices (Windows and Android speak the same protocol).
// Protocol "moveit-chat" v2, one line per frame over TCP port 50621. It is separate from MIP4 and never touches it. Only version 2 exists: anything else is refused,
// and there is no plain-text mode, so a message is never sent unless the encrypted channel was established first (ChatCrypto.cs explains the cryptography).
//   client -> {"t":"hello","v":2,"id":C,"nonce":n1,"eph":Ec}                                    Ec, Es: new ephemeral P-256 public keys for this connection
//   server -> {"t":"hello","v":2,"id":S,"nonce":n2,"eph":Es,"sig":sign("moveit-chat-srv-v2",C,n1,n2,Ec,Es)}   the server proves who it is
//   client -> {"t":"auth","sig":sign("moveit-chat-cli-v2",S,n1,n2,Ec,Es)}                       the client proves who it is
//   both     derive the keys (ECDH + HKDF); from here every line is the base64 of an AES-GCM frame
//   server -> (encrypted) {"t":"ready"}                                                          the client reads it: proof that both sides have the same keys
//   then      {"t":"msg",...} {"t":"ack"} {"t":"gmsg"} {"t":"gkey"} ... inside encrypted frames
// Group messages (Phase 4) are encrypted a second time with a GROUP KEY that only the group's devices hold (ChatGroupKeys.cs): {"t":"gmsg","v":2,...,"ep":keyVersion,"ct":ciphertext,"sig":...}.
// The owner of a group makes the keys and sends them as {"t":"gkey"} over each member's own encrypted connection; the member answers {"t":"gkack"} once it stored the key.
// Both sides must be devices that are PAIRED and approved here, with the public key from pairing: the signatures are checked against that key.
// The listener runs only while the chat page is open or background receiving is on; background lifetime comes in Phase 7.
public static partial class ChatEngine
{
    public const int Port = 50621, MaxText = 8000, MaxLine = 131072, MaxSessions = 20, SessionMaxMs = 12 * 3600 * 1000, GroupMsgVersion = 2, MaxCt = 33000;   // MaxCt: 8000 characters of up to 3 bytes each, plus nonce and tag, as base64
    public static readonly string[] Caps = { "ov1", "gov1", "gtl1", "fov1", "prof1", "clip1" };   // what this version understands beyond the basics: ov1 = one-view messages between two devices, gov1 = one-view messages in a group, gtl1 = disappearing messages in a group, fov1 = one-view images, clip1 = clipboard items (text and small pictures). Sent inside the encrypted channel (a peer without it is never sent one-view frames)
    const string OldTimerText = "That device runs an older Move It that cannot make group messages disappear (it would keep them). Update Move It on it, then try again. Nothing was sent to it.";
    const string OldVersionText = "That device runs an older Move It that cannot receive one-view messages (it would never show them). Update Move It on it, then try again. Nothing was sent.";
    static readonly object gate = new();
    static TcpListener? listener;
    static CancellationTokenSource? cts;
    static readonly Dictionary<string, Session> sessions = new();
    static readonly SemaphoreSlim handshakes = new(8);   // at most 8 half-open connections at once
    static readonly SemaphoreSlim remoteHandshakes = new(4);   // outside the private ranges: their own few slots, so a flood from the internet can never use up the slots of local chat (Phase 9B+)
    public static event Action<string>? Changed;   // device ID whose conversation or connection changed (any thread)
    public static event Action<string>? Presence;  // device ID that connected or disconnected (any thread)
    static readonly HashSet<string> flushing = new();
    static readonly Dictionary<string, (int Fails, long Next)> backoff = new();

    public static event Action<string>? MessageArrived;   // a NEW message came in (never for a repeat) (any thread)

    // ---- background receiving. Without it the listener only runs while the chat page is open. It is opt-in: the person chooses how long it runs and it ends by
    // itself. Only "until I stop it" is remembered for the next start of Move It. It works while Move It is RUNNING (the tray keeps it alive when the window is
    // closed): it does not run when Move It is closed, and a shutdown or a forced end stops it. Messages travel over the encrypted channel (ChatCrypto.cs) and are saved sealed (ChatVault.cs).
    static long bgUntil;   // 0 = off, long.MaxValue = until stopped, otherwise the end as unix milliseconds
    static int bgGen;
    static bool pageOpen;
    static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static string BgFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "background.txt");
    public static bool BackgroundActive { get { lock (gate) return bgUntil == long.MaxValue || (bgUntil != 0 && (NowMs() < bgUntil || FilesBusy)); } }
    public static long BackgroundUntil { get { lock (gate) return bgUntil; } }
    public static event Action? BackgroundChanged;
    public static event Action? BackgroundEnding;    // about 5 minutes before the end
    public static event Action? BackgroundExpired;   // the chosen time is over

    /// minutes: 0 = until the person stops it
    public static bool StartBackground(int minutes, out string error)
    {
        if (!Start(out error)) return false;
        int gen;
        lock (gate) { bgUntil = minutes < 0 ? UntilFilesDone : minutes == 0 ? long.MaxValue : NowMs() + minutes * 60_000L; gen = ++bgGen; }
        try { if (minutes == 0) { Directory.CreateDirectory(Path.GetDirectoryName(BgFile)!); File.WriteAllText(BgFile, "forever"); } else File.Delete(BgFile); } catch { }
        BackgroundChanged?.Invoke();
        _ = Task.Run(() => BgWatch(gen));
        return true;
    }

    public static void StopBackground()
    {
        // first Stop during a transfer: no more hosting after it, but no transfer is cut. Stop again to end everything now.
        if (FilesBusy && BackgroundUntil != UntilFilesDone) { StartBackground(-1, out _); return; }
        lock (gate) { bgUntil = 0; bgGen++; }
        try { File.Delete(BgFile); } catch { }
        BackgroundChanged?.Invoke();
        bool open; lock (gate) open = pageOpen;
        if (!open) Stop();   // nothing else needs the listener
    }

    static int sweeping;
    static async Task SweepLoop()
    {
        while (true)
        {
            try { foreach (var peer in ChatStore.Sweep()) Changed?.Invoke(peer); } catch { }
            try { foreach (var key in ChatGroupStore.Sweep()) Changed?.Invoke(key); } catch { }
            try { foreach (var peer in ChatOneViewFiles.Sweep()) Changed?.Invoke(peer); } catch { }   // one-view pictures nobody opened within 7 days
            await Task.Delay(5_000);
        }
    }

    public static void ResumeBackground()
    {
        if (Interlocked.Exchange(ref sweeping, 1) == 0) _ = Task.Run(SweepLoop);
        try { if (File.Exists(BgFile) && File.ReadAllText(BgFile).Trim() == "forever") StartBackground(0, out _); } catch { }
    }

    static async Task BgWatch(int gen)
    {
        bool warned = false;
        while (true)
        {
            await Task.Delay(10_000);
            long u; lock (gate) { if (gen != bgGen) return; u = bgUntil; }
            if (u == long.MaxValue) return;
            var left = u - NowMs();
            if (left <= 0)
            {
                if (FilesBusy) continue;   // never shut down in the middle of a transfer
                if (u != UntilFilesDone) BackgroundExpired?.Invoke();
                StopBackground(); return;
            }
            if (left <= 300_000 && !warned) { warned = true; BackgroundEnding?.Invoke(); }   // a warning before the shutdown
        }
    }

    static CancellationTokenSource? warmCts;   // lives while the chat page is open: ends every prewarm in flight when the page closes (or the chat is locked / stopped)
    public static void EnterPage() { lock (gate) { pageOpen = true; warmCts ??= new CancellationTokenSource(); } }

    /// the chat page was closed: the listener stops unless background receiving is on
    public static void LeavePage()
    {
        lock (gate) { pageOpen = false; try { warmCts?.Cancel(); } catch { } warmCts = null; }   // prewarm stops with the page
        if (!BackgroundActive) Stop();
    }

    /// ends the session with a device (it was removed, or no longer trusted). It can connect again only if it is still paired.
    public static void Disconnect(string peer)
    {
        Session? s; lock (gate) sessions.TryGetValue(peer, out s);
        s?.Close();
    }

    /// "connected" = a live, authenticated connection exists right now (not only that the device was seen before)
    public static bool IsOnline(string peer) { lock (gate) return sessions.ContainsKey(peer); }

    /// the kind of link a live chat with [peer] runs on, in words ("Wi-Fi", "Ethernet (wired)", "USB tethering" ...), or null when it is not connected
    public static string? LinkOf(string peer) { lock (gate) return sessions.TryGetValue(peer, out var s) ? (s.Relayed ? "Remote (through your relay, end-to-end encrypted)" : ChatNet.Label(s.Link)) : null; }   // a chat through the relay says so (Phase 9C)

    // the networks changed (Wi-Fi switched, a cable was pulled, tethering ended): a chat whose own address is gone cannot work any more, so it is closed now instead of timing out after a minute.
    // The next send connects again over what is there now. A chat on an address that is still there is not touched.
    static void NetworkChanged()
    {
        List<Session> list;
        lock (gate) list = sessions.Values.ToList();
        foreach (var s in list)
        {
            var mine = s.LocalIp;
            if (mine != null && !s.Dead && !ChatNet.IsLocalAddress(mine)) s.Close();
        }
        WarmReset();   // do not wait for the next beat or an old delay: the page connects again over what is there now (Local first; Global only while it is armed)
        Interlocked.Exchange(ref netChanged, 1);   // a chat on a Global link looks for the Local path again at once (ProbeTick)
    }

    sealed class Session
    {
        public string Peer = "";
        public TcpClient C = null!;
        public Stream Ns = null!;   // the network stream, or (over a relay) the TLS stream to the relay
        public bool Relayed;   // runs through a relay (Phase 9C): always counts as remote
        public readonly SemaphoreSlim W = new(1, 1);
        public readonly long Started = Environment.TickCount64;   // a session lives at most SessionMaxMs: then both sides connect again with NEW keys (session expiry)
        public long LastRx = Environment.TickCount64;   // when anything was last heard (a ping counts): a connection silent for a minute is dead
        public volatile bool Dead;
        public ChatCrypto.Channel? Ch;   // set when the handshake is over: nothing is sent or accepted before
        public readonly ClipWire.Assembler Clip = new();   // the clipboard item that is arriving on this session (Phase 5)
        public volatile string[]? PeerCaps;   // what the other device told us it understands (null = not known yet; an older version never tells)
        string? link, localIp;
        /// the kind of network link this chat runs on (Phase 9A): ethernet, usb, wifi, wifidirect, other, virtual or routed. Worked out once.
        public string Link { get { if (link == null) { if (Relayed) link = "remote"; else { try { link = C.Client.RemoteEndPoint is IPEndPoint ep ? ChatNet.KindOf(ep.Address) : "other"; } catch { link = "other"; } } } return link; } }
        /// which transport this session runs on (Phase 11): a relay, a direct connection from outside the private ranges, or the local network
        public ChatTransportKind Kind => Relayed ? ChatTransportKind.Relay : Link == "remote" ? ChatTransportKind.Remote : ChatTransportKind.Local;
        /// the address of THIS laptop that the connection uses (null when it cannot be read any more)
        public string? LocalIp { get { if (localIp == null) { try { localIp = (C.Client.LocalEndPoint as IPEndPoint)?.Address.ToString(); } catch { } } return localIp; } }
        public void Close() { Dead = true; try { C.Close(); } catch { } try { Ch?.Wipe(); } catch { } }   // the keys of an ended session are zeroed (Phase 10A+)
    }

    // the version, both IDs, both nonces and both ephemeral keys are all signed: nothing in the handshake can be changed on the way
    static byte[] SrvBytes(string clientId, string n1, string n2, string ec, string es) => Encoding.UTF8.GetBytes(string.Join("\n", "moveit-chat-srv-v2", clientId, n1, n2, ec, es));
    static byte[] CliBytes(string serverId, string n1, string n2, string ec, string es) => Encoding.UTF8.GetBytes(string.Join("\n", "moveit-chat-cli-v2", serverId, n1, n2, ec, es));

    static Task Write(Stream s, object o, CancellationToken ct) => s.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o) + "\n"), ct).AsTask();

    // one line, or null when the other side closed. A line longer than [max] is an error.
    static async Task<string?> Read(Stream s, CancellationToken ct, int max)
    {
        var ms = new MemoryStream(); var one = new byte[1];
        while (true)
        {
            if (await s.ReadAsync(one, 0, 1, ct) == 0) return null;
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(ms.ToArray());
            if (ms.Length >= max) throw new IOException("line too long");
            ms.WriteByte(one[0]);
        }
    }

    public static bool Start(out string error)
    {
        lock (gate)
        {
            error = "";
            if (listener != null) return true;
            try
            {
                var l = new TcpListener(IPAddress.Any, Port); l.Start();
                var c = new CancellationTokenSource();
                listener = l; cts = c;
                ChatNet.Changed += NetworkChanged; ChatNet.Changed += RelayRestart; ChatNet.Changed += UpnpRestart; ChatNet.Watch(); ChatRemote.Changed += RemoteChanged; ChatRemote.Changed += RelayRefresh; ChatRemote.Changed += UpnpRefresh;
                _ = Task.Run(() => AcceptLoop(l, c.Token));
                _ = Task.Run(() => FlushLoop(c.Token));
                _ = Task.Run(ChatVault.CleanTemp);   // leftovers of an interrupted save are removed (Phase 10B)
                RelayRefresh();   // remote access that is still on and has a relay: wait there for the allowed devices (Phase 9C)
                UpnpRefresh();   // remote access that is still on with the automatic router port: ask the router again (Phase 9D)
                return true;
            }
            catch { error = "Chat could not listen on port " + Port + ". Another program may be using it."; return false; }
        }
    }

    public static void Stop()
    {
        List<Session> all;
        lock (gate)
        {
            try { cts?.Cancel(); } catch { }
            try { warmCts?.Cancel(); } catch { }   // a stopped chat (also: locked) prewarms nothing
            try { listener?.Stop(); } catch { }
            if (listener != null) { ChatNet.Changed -= NetworkChanged; ChatNet.Changed -= RelayRestart; ChatNet.Changed -= UpnpRestart; ChatNet.Unwatch(); ChatRemote.Changed -= RemoteChanged; ChatRemote.Changed -= RelayRefresh; ChatRemote.Changed -= UpnpRefresh; }
            listener = null; cts = null;
            all = sessions.Values.ToList(); sessions.Clear();
        }
        RelayRefresh();   // the chat is not running any more: the waiting connections on the relay end
        UpnpRefresh();   // ... and the router port is closed again
        lock (backoff) backoff.Clear();
        lock (notes) { notes.Clear(); lastKind.Clear(); }   // the local notes about Local / Global changes live only while the chat runs
        foreach (var s in all) s.Close();   // closing the sockets ends every read loop
    }

    static async Task AcceptLoop(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(ct); } catch { break; }
            if (c.Client.RemoteEndPoint is not IPEndPoint ep || !SourceAllowed(ep.Address)) { c.Close(); continue; }   // private networks only, unless remote access is on (Phase 9B)
            var remote = !ChatPairNet.IsPrivate(ep.Address);
            var slots = remote ? remoteHandshakes : handshakes;
            if (!remote && !ChatGuard.Enter(ep.Address)) { c.Close(); continue; }   // one local address cannot use up the shared places, and one that keeps failing is not answered for a while (Phase 10B)
            if (!slots.Wait(0)) { if (!remote) ChatGuard.Leave(ep.Address); c.Close(); continue; }
            _ = Task.Run(() => Incoming(c, ep.Address, remote, slots, ct));
        }
    }

    // remote access (Phase 9B): a connection from outside the private ranges is looked at only when remote access is ON, at most 10 tries per minute from one address,
    // and not at all from an address that failed the handshake too often (Phase 9B+, see ChatRemote)
    static bool SourceAllowed(IPAddress ip)
    {
        if (ChatPairNet.IsPrivate(ip)) return true;
        if (!ChatRemote.Enabled) return false;
        return ChatRemote.SourceOk(ip);
    }

    // turning remote access off (or removing a device from it) closes the remote chats that are no longer allowed, at once
    static void UpnpRefresh() => ChatUpnp.Refresh(listener != null);
    static void UpnpRestart() => ChatUpnp.Restart(listener != null);

    static void RemoteChanged()
    {
        List<Session> list;
        lock (gate) list = sessions.Values.Where(x => x.Link == "remote").ToList();
        foreach (var s in list) if (!ChatRemote.Allows(s.Peer) && !(s.Relayed && ServerRelayFor(s.Peer) != null)) s.Close();
        WarmReset();   // armed, renewed, expired or revoked: connect again over what is allowed now
    }

    sealed class Hs { public volatile bool Spoke; public bool Relayed; public string? Expect; }   // the other side sent something (so a failed handshake is a real failure, not a connection that was only opened and closed)

    // [stream] and [expect] are set for a connection that came through the relay (Phase 9C): the stream is the TLS stream to the relay, and only the device of that room may speak
    static async Task Incoming(TcpClient c, IPAddress ip, bool remote, SemaphoreSlim slots, CancellationToken ct, Stream? stream = null, string? expect = null)
    {
        Session? s = null; var hs = new Hs { Relayed = stream != null, Expect = expect };
        try { s = await HandshakeServer(c, ct, remote, hs, stream); } catch { hs.Spoke = true; } finally { slots.Release(); if (!remote && stream == null) ChatGuard.Leave(ip); }   // any error, a timeout included, counts as a failure
        if (s == null) { if (remote && hs.Spoke && !hs.Relayed) ChatRemote.Failed(ip); else if (!remote && hs.Spoke && !hs.Relayed) ChatGuard.Failed(ip); c.Close(); return; }
        if (!remote && !hs.Relayed) ChatGuard.Succeeded(ip);
        if (remote)
        {
            int open; lock (gate) open = sessions.Values.Count(x => x.Link == "remote");
            var viaServer = hs.Relayed && ServerRelayFor(s.Peer) != null;
            if ((!viaServer && !ChatRemote.Allows(s.Peer)) || open >= (viaServer ? ChatServerRelay.MaxMembersThroughRelay : ChatRemote.MaxRemoteSessions)) { s.Close(); return; }   // not allowed remotely (or turned off a moment ago), or too many remote chats are open
        }
        if (!Register(s, true)) { s.Close(); return; }
        if (!hs.Relayed) ChatPeers.Note(s.Peer, ip);
        NoteKind(s.Peer, s.Kind);
        Changed?.Invoke(s.Peer); Presence?.Invoke(s.Peer);
        _ = FlushPeer(s.Peer, true);   // the device is here: send what was waiting for it
        _ = Task.Run(() => ChatHost.OnSession(s.Peer));
        await Loop(s);
    }

    static async Task<Session?> HandshakeServer(TcpClient c, CancellationToken ct, bool remote, Hs hs, Stream? stream = null)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(ct); t.CancelAfter(remote ? 5_000 : 10_000);   // from outside: a shorter time, so a silent connection holds a slot only briefly
        var ns = stream ?? c.GetStream();
        var hello = await Read(ns, t.Token, 1024);
        if (hello == null) return null;
        hs.Spoke = true;
        using var d = JsonDocument.Parse(hello);
        var r = d.RootElement;
        if (r.GetProperty("t").GetString() != "hello" || r.GetProperty("v").GetInt32() != ChatCrypto.Version) return null;   // no other version, no plain-text mode
        var id = r.GetProperty("id").GetString(); var n1 = r.GetProperty("nonce").GetString(); var ec = r.GetProperty("eph").GetString();
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(n1) || n1.Length > 64 || string.IsNullOrEmpty(ec) || ec.Length > 200) return null;
        if (hs.Expect != null && id != hs.Expect) return null;   // through a relay only the device of that room may speak
        if (remote && !ChatRemote.Allows(id) && !(hs.Relayed && ServerRelayFor(id) != null)) return null;   // from outside, only a device allowed for remote access gets any answer: a stranger learns nothing, not even whether a device is paired here
        var dev = ChatDevices.Get(id);
        var devKey = dev is { Approved: true } ? dev.PublicKey : ChatHost.ServerPeerKey(id);   // a paired device, or a device of a server that may host together with this one
        if (devKey == null) return null;
        var me = ChatId.DeviceId();
        var n2 = ChatId.B64(RandomNumberGenerator.GetBytes(16));
        using var eph = new ChatCrypto.Eph();
        var es = eph.Public;
        await Write(ns, new { t = "hello", v = ChatCrypto.Version, id = me, nonce = n2, eph = es, sig = ChatId.B64(ChatId.Sign(SrvBytes(id, n1, n2, ec, es))) }, t.Token);
        var auth = await Read(ns, t.Token, 1024);
        if (auth == null) return null;
        using var d2 = JsonDocument.Parse(auth);
        var r2 = d2.RootElement;
        var sig = r2.GetProperty("sig").GetString();
        if (r2.GetProperty("t").GetString() != "auth" || string.IsNullOrEmpty(sig) || !ChatId.Verify(ChatId.Unb64(devKey), CliBytes(me, n1, n2, ec, es), ChatId.Unb64(sig))) return null;
        var (c2s, s2c) = ChatCrypto.DeriveKeys(eph.Agree(ec), id, me, n1, n2, ec, es);
        var s = new Session { Peer = id, C = c, Ns = ns, Relayed = hs.Relayed, Ch = new ChatCrypto.Channel(s2c, c2s, client: false) };
        try { await ns.WriteAsync(Encoding.UTF8.GetBytes(s.Ch.Seal(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { t = "ready", caps = Caps }))) + "\n"), t.Token); }   // the first encrypted frame: key confirmation (an older version only looks at "t")
        catch { s.Ch.Wipe(); throw; }   // never leave the keys of a session that did not start (Phase 10A+)
        return s;
    }

    // ---- Connect: a RACE between the transports (Phase 11: fast start). The numbers and the order come from ChatTransportPolicy (pure, tested; ChatTransportPolicy.kt is the Android twin):
    // local candidates start at once, the remote address 300 ms later, the relay 250 ms after that (earlier when everything before it has already failed). The first FULLY AUTHENTICATED
    // session wins (the signed handshake below is unchanged: a socket that connects but cannot prove who it is never wins), the others are cancelled and closed.
    // Remote and relay are in the plan only when remote access is ON and this device is allowed (ChatRemote.Allows); with it off there is no internet attempt of any kind.
    static readonly Dictionary<string, ChatTransportKind> lastTransport = new();   // which transport won last time, tried first next time. In memory only: nothing is written (a sealed copy comes with the per-conversation mode)

    // the mode of a conversation (Local / Global / Auto, sealed in ChatRemote; a global default for the rest). A mode is a preference, never a permission: Global and Auto use the internet only while it is armed and the device allowed.
    static ChatLinkMode ModeFor(string peer) => ChatRemote.ModeOf(peer);

    static async Task<Session> Connect(string peer, CancellationToken ct = default, ChatConnectGoal goal = ChatConnectGoal.Any)
    {
        var dev = ChatDevices.Get(peer);
        var devKey = (dev is { Approved: true } ? dev.PublicKey : ChatHost.ServerPeerKey(peer)) ?? throw new InvalidOperationException("This device is not paired.");
        var ips = ChatNet.Order(ChatPeers.Ips(peer)).Select(x => IPAddress.TryParse(x, out var ip) && ChatPairNet.IsPrivate(ip) ? ip : null).OfType<IPAddress>().ToList();   // addresses inside one of our networks first, wired before wireless
        var remote = ChatRemote.Allows(peer) ? ChatRemote.Endpoint(peer) : null;   // only when remote access is on AND this device was allowed
        var remoteTo = remote is { Length: > 0 } ? ChatRemote.Parse(remote) : null;
        var serverRelay = ServerRelayFor(peer);
        var relayTo = serverRelay != null ? ChatRemote.ParseRelay(serverRelay) : ChatRemote.Allows(peer) ? ChatRemote.ParseRelay(ChatRemote.Relay) : null;   // the relay the person runs (Phase 9C), only when remote access is on and the device allowed (a group server's relay has its own rules)
        if (ips.Count == 0 && remoteTo == null && relayTo == null) throw new InvalidOperationException("No address is known for this device yet. Use \"Set address\", or open Messages on the other device and send from there first.");
        var globalOk = ChatRemote.Allows(peer) || serverRelay != null;   // "armed": remote access on and the device allowed (or a server relay)
        var mode = serverRelay != null && !ChatRemote.Allows(peer) ? ChatLinkMode.Auto : goal == ChatConnectGoal.GlobalOnly ? ChatLinkMode.Global : goal == ChatConnectGoal.LocalOnly ? ChatLinkMode.Local : ModeFor(peer);   // a group server's relay keeps its own rules: a Local mode of the direct chat does not switch it off
        var res = ChatTransportPolicy.Resolve(mode, globalOk, globalOk, false);
        ChatTransportKind last; lock (lastTransport) lastTransport.TryGetValue(peer, out last);
        if (last == ChatTransportKind.None) last = ChatRemote.LastTransportOf(peer);   // the sealed copy: the transport that worked last time starts first
        var plan = ChatTransportPolicy.PlanForGoal(goal, res, ips.Count > 0, remoteTo != null, relayTo != null, last);
        if (plan.Count == 0)
            throw new InvalidOperationException(goal == ChatConnectGoal.GlobalOnly ? (!res.AllowGlobal ? "Global is off for this device. Turn it on first." : "No address or relay is saved for this device.")
                : goal == ChatConnectGoal.LocalOnly ? "No local address is known for this device yet."
                : "Could not reach the device. Chat must be open on it, on the same network.");
        string? relayProblem = null, why = null;   // why = the readable reason of a handshake that failed (kept for the message when nothing wins)
        var all = CancellationTokenSource.CreateLinkedTokenSource(ct); all.CancelAfter(ChatTransportPolicy.ConnectCapMs);   // the whole connect is capped
        var tasks = new Task<(Session? S, ChatTransportKind K)>[plan.Count];
        for (var i = 0; i < plan.Count; i++)
        {
            var a = plan[i]; var prior = tasks.Take(i).ToArray();
            tasks[i] = Attempt(a, prior);
        }
        async Task<(Session? S, ChatTransportKind K)> Attempt(ChatAttempt a, Task[] before)
        {
            try
            {
                if (a.StartDelayMs > 0 && before.Length > 0)   // wait for the head start, but not when everything before has already failed
                    await Task.WhenAny(Task.Delay(a.StartDelayMs, all.Token), Task.WhenAll(before.Select(x => x.ContinueWith(_ => { }))));
                if (all.IsCancellationRequested) return (null, a.Kind);
                using var own = CancellationTokenSource.CreateLinkedTokenSource(all.Token); own.CancelAfter(a.TimeoutMs);
                TcpClient? found = null; IPAddress? usedIp = null; Stream? relayStream = null;
                if (a.Kind == ChatTransportKind.Local)
                {
                    var w = await ConnectFirst(ips, Port, ChatTransportPolicy.LocalConnectMs, 100, own.Token);
                    if (w == null) return (null, a.Kind);
                    found = w.Value.C; usedIp = w.Value.Ip;
                }
                else if (a.Kind == ChatTransportKind.Remote)
                {
                    // the address typed for remote access (the handshake below still proves who it is). DNS and the connect share one 4 s budget.
                    var addrs = IPAddress.TryParse(remoteTo!.Value.Host, out var lit) ? new[] { lit } : await Dns.GetHostAddressesAsync(remoteTo.Value.Host, own.Token);
                    var w = await ConnectFirst(addrs.Take(4).ToList(), remoteTo.Value.Port, ChatTransportPolicy.RemoteConnectMs, 250, own.Token);
                    if (w == null) return (null, a.Kind);
                    found = w.Value.C; usedIp = w.Value.Ip;
                }
                else
                {
                    // no direct way: through the relay. Both devices connect out to it; the handshake below still proves who it is.
                    try
                    {
                        var o = await RelayOpen(relayTo!.Value.Host, relayTo.Value.Port, RelayRoom(ChatId.DeviceId(), peer), "dial", ChatTransportPolicy.RelayOverallMs, own.Token);
                        if (o.Answer == "ok") { found = o.C; relayStream = o.S; } else { o.C.Close(); relayProblem = "The device is not waiting on the relay (is chat open on it, with remote access and the same relay address?)."; return (null, a.Kind); }
                    }
                    catch (AuthenticationException) { relayProblem = "The relay's certificate is not trusted."; return (null, a.Kind); }
                    catch { relayProblem ??= "The relay could not be reached."; return (null, a.Kind); }
                }
                // the 1500 ms / 4000 ms are for REACHING the device; the handshake that follows has the whole-connect cap (10 s). The relay's 8000 ms cover everything, handshake included.
                var s = await HandshakeClient(peer, devKey, found, relayStream, usedIp, a.Kind == ChatTransportKind.Relay ? own.Token : all.Token);   // a session counts only when it is fully authenticated
                return (s, a.Kind);
            }
            catch (InvalidOperationException ex) { why ??= ex.Message; return (null, a.Kind); }   // e.g. the device could not prove who it is: the reason is kept
            catch { return (null, a.Kind); }
        }
        var pending = tasks.ToList();
        (Session? S, ChatTransportKind K) win = (null, ChatTransportKind.None);
        while (pending.Count > 0 && win.S == null)
        {
            var d = await Task.WhenAny(pending); pending.Remove(d);
            var r = await d;   // an attempt never throws: it returns no session instead
            if (r.S != null) win = r;
        }
        all.Cancel();   // the losers stop; one that still finishes its handshake is closed (its keys zeroed) as soon as it is done
        foreach (var p in pending) _ = p.ContinueWith(x => { if (x.Status == TaskStatus.RanToCompletion) x.Result.S?.Close(); });
        if (win.S != null) { lock (lastTransport) lastTransport[peer] = win.K; return win.S; }
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (why != null) throw new InvalidOperationException(why);
        if (goal == ChatConnectGoal.GlobalOnly) throw new InvalidOperationException("Could not reach the device over Global." + (relayProblem != null ? " " + relayProblem : ""));
        if (goal == ChatConnectGoal.LocalOnly) throw new InvalidOperationException("Could not reach the device on the local network.");
        throw new InvalidOperationException("Could not reach the device. Chat must be open on it, on the same network" + (remoteTo != null && res.AllowGlobal ? ", or at its remote address" : "") + (relayTo != null && res.AllowGlobal ? ", or through the relay. " + relayProblem : "."));
    }

    // connects to the first address that answers (the others are cancelled and closed). [staggerMs] between the starts, [timeoutMs] for each.
    static async Task<(TcpClient C, IPAddress Ip)?> ConnectFirst(List<IPAddress> ips, int port, int timeoutMs, int staggerMs, CancellationToken ct)
    {
        if (ips.Count == 0) return null;
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task<(TcpClient C, IPAddress Ip)?> One(IPAddress ip, int delay)
        {
            var c = new TcpClient(ip.AddressFamily);
            try
            {
                if (delay > 0) await Task.Delay(delay, stop.Token);
                using var t = CancellationTokenSource.CreateLinkedTokenSource(stop.Token); t.CancelAfter(timeoutMs);
                await c.ConnectAsync(ip, port, t.Token);
                return (c, ip);
            }
            catch { c.Dispose(); return null; }
        }
        var pending = ips.Select((ip, i) => One(ip, i * staggerMs)).ToList();
        (TcpClient C, IPAddress Ip)? win = null;
        while (pending.Count > 0 && win == null) { var d = await Task.WhenAny(pending); pending.Remove(d); win = await d; }
        stop.Cancel();
        foreach (var p in pending) _ = p.ContinueWith(x => { if (x.Status == TaskStatus.RanToCompletion && x.Result is { } r) r.C.Dispose(); });
        return win;
    }

    // the client side of the signed handshake (unchanged from before the race): hello, check the proof of the device, auth, keys, the "ready" frame. Throws unless the session is fully authenticated.
    static async Task<Session> HandshakeClient(string peer, string devKey, TcpClient found, Stream? relayStream, IPAddress? usedIp, CancellationToken ct)
    {
        try
        {
            using var t2 = CancellationTokenSource.CreateLinkedTokenSource(ct); t2.CancelAfter(10_000);   // the race below also cancels it when another transport won
            var ns = relayStream ?? found.GetStream();
            var me = ChatId.DeviceId();
            var n1 = ChatId.B64(RandomNumberGenerator.GetBytes(16));
            using var eph = new ChatCrypto.Eph();
            var ec = eph.Public;
            await Write(ns, new { t = "hello", v = ChatCrypto.Version, id = me, nonce = n1, eph = ec }, t2.Token);
            var line = await Read(ns, t2.Token, 1024) ?? throw new IOException("closed");
            using var d = JsonDocument.Parse(line);
            var r = d.RootElement;
            var n2 = r.GetProperty("nonce").GetString() ?? ""; var sig = r.GetProperty("sig").GetString() ?? ""; var es = r.GetProperty("eph").GetString() ?? "";
            if (r.GetProperty("t").GetString() != "hello" || r.GetProperty("v").GetInt32() != ChatCrypto.Version || r.GetProperty("id").GetString() != peer || n2.Length is 0 or > 64 || sig.Length == 0 || es.Length is 0 or > 200
                || !ChatId.Verify(ChatId.Unb64(devKey), SrvBytes(me, n1, n2, ec, es), ChatId.Unb64(sig)))
                throw new InvalidOperationException("That device could not prove who it is, or it uses an older chat version. Nothing was sent.");
            await Write(ns, new { t = "auth", sig = ChatId.B64(ChatId.Sign(CliBytes(peer, n1, n2, ec, es))) }, t2.Token);
            var (c2s, s2c) = ChatCrypto.DeriveKeys(eph.Agree(es), me, peer, n1, n2, ec, es);
            var ch = new ChatCrypto.Channel(c2s, s2c, client: true);
            try
            {
            var ready = await Read(ns, t2.Token, 1024);
            if (ready == null) throw new InvalidOperationException("The device did not accept the connection.");
            using var d3 = JsonDocument.Parse(ch.Open(ready));   // fails unless both sides derived the same keys
            if (d3.RootElement.GetProperty("t").GetString() != "ready") throw new InvalidOperationException("The device did not accept the connection.");
            if (usedIp != null) ChatPeers.Note(peer, usedIp);   // the address that worked is tried first next time
            return new Session { Peer = peer, C = found, Ns = ns, Relayed = relayStream != null, Ch = ch, PeerCaps = ParseCaps(d3.RootElement, "caps") };   // an older device sends none: then it is known to have none
            }
            catch { ch.Wipe(); throw; }   // the handshake failed after the keys existed: they are zeroed, not left behind (Phase 10A+)
        }
        catch (CryptographicException) { found.Dispose(); throw new InvalidOperationException("The secure connection could not be set up."); }
        catch { found.Dispose(); throw; }
    }

    static bool Register(Session s, bool incoming) { lock (gate) return RegisterLocked(s, incoming); }

    // one session per device. If both devices connect at the same moment, the connection started by the device with the SMALLER ID is kept (both sides decide the same).
    static bool RegisterLocked(Session s, bool incoming)
    {
        if (sessions.Count >= MaxSessions && !sessions.ContainsKey(s.Peer)) return false;
        if (sessions.TryGetValue(s.Peer, out var old))
        {
            if (!incoming || string.CompareOrdinal(s.Peer, ChatId.DeviceId()) >= 0) return false;
            old.Close(); sessions[s.Peer] = s; return true;
        }
        sessions[s.Peer] = s; return true;
    }

    static async Task<Session> GetSession(string peer, CancellationToken ct = default)
    {
        lock (gate) { if (sessions.TryGetValue(peer, out var alive)) return alive; }
        var announce = FirstTry(peer);   // the first try after a drop shows "Connecting..."; the quiet retries after it do not make the label flap
        Dial(peer, 1); if (announce) Presence?.Invoke(peer);
        Session n;
        try { n = await Connect(peer, ct); }
        catch { Dial(peer, -1); if (announce) Presence?.Invoke(peer); throw; }
        Dial(peer, -1);
        bool ok; lock (gate) ok = RegisterLocked(n, false);
        if (!ok)
        {
            n.Close();
            lock (gate) { if (sessions.TryGetValue(peer, out var other)) return other; }
            throw new InvalidOperationException("The connection changed. Try again.");
        }
        try { await Send(n, new { t = "caps", f = Caps }); } catch { }   // tells the device that accepted us what this version understands (the first frame we send)
        _ = Task.Run(() => Loop(n));
        _ = Task.Run(() => ChatHost.OnSession(peer));
        NoteKind(peer, n.Kind);   // Local <-> Global: a note in the conversation (local only) and the transport that won is remembered (sealed)
        Changed?.Invoke(peer); Presence?.Invoke(peer);
        _ = Task.Run(() => FlushPeer(peer, true));   // the session is ready: what waits for this device goes out NOW, not at the next tick (a flush already running for it makes this one do nothing)
        return n;
    }

    static string[] ParseCaps(JsonElement r, string name)
    {
        if (!r.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
        return a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length is > 0 and <= 16).Take(16).ToArray();
    }

    /// does the other device understand [cap]? For a connection that WE opened this is known at once; for one the device opened its "caps" frame is its first frame (waits up to 2 seconds).
    static async Task<bool> PeerHas(Session s, string cap)
    {
        for (int i = 0; i < 20 && s.PeerCaps == null && !s.Dead; i++) await Task.Delay(100);
        return s.PeerCaps != null && s.PeerCaps.Contains(cap);
    }

    static async Task Send(Session s, object o)
    {
        await s.W.WaitAsync();
        try
        {
            using var t = new CancellationTokenSource(10_000);
            var frame = s.Ch!.Seal(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o)));   // under the write lock: frames and counters stay in the same order
            await s.Ns.WriteAsync(Encoding.UTF8.GetBytes(frame + "\n"), t.Token);
        }
        finally { s.W.Release(); }
    }

    /// the own profile changed: every connected device that understands it gets it now (the others get it when they connect)
    public static void SendProfileToAll()
    {
        List<Session> list; lock (gate) list = sessions.Values.ToList();
        foreach (var x in list) { var s = x; _ = Task.Run(async () => { try { if (await PeerHas(s, "prof1")) await Send(s, ChatProfiles.Frame()); } catch { } }); }
    }

    static async Task Loop(Session s)
    {
        int count = 0, clipCount = 0; long window = Environment.TickCount64;
        _ = Task.Run(() => Keepalive(s));
        if (ChatRelaySecret.ToSend(s.Peer) is { } roomKey) _ = Task.Run(async () => { try { await Send(s, new { t = "rkey", k = roomKey }); } catch { } });
        _ = Task.Run(async () => { try { if (await PeerHas(s, "prof1")) await Send(s, ChatProfiles.Frame()); } catch { } });   // who we are: name, photo and kind (Phase 6b), only to a device that understands it
        try
        {
            while (true)
            {
                var raw = await Read(s.Ns, CancellationToken.None, MaxLine);
                if (raw == null) break;
                var line = Encoding.UTF8.GetString(s.Ch!.Open(raw));   // a frame that is not authentic or not the next one throws: the session ends
                s.LastRx = Environment.TickCount64;
                if (Environment.TickCount64 - window > 10_000) { window = Environment.TickCount64; count = 0; clipCount = 0; }
                using var d = JsonDocument.Parse(line);
                var r = d.RootElement;
                if (!Paired(s.Peer) && !ServerPeerFrames.Contains(S(r, "t") ?? "")) continue;   // not paired here: group frames only
                var (isFile, free) = await HandleFile(s, r);
                if (IsClipFrame(r)) { if (++clipCount > 160) break; await HandleClip(s, r); continue; }   // a picture is up to 107 frames: its own limit (one picture per 10 seconds), so it never trips the normal flood limit
                if (!free && ++count > 40) break;   // flooding closes the session
                if (isFile) continue;
                switch (r.GetProperty("t").GetString())
                {
                    case "msg": case "tmsg":
                    {
                        var id = r.GetProperty("id").GetString(); var text = r.GetProperty("text").GetString();
                        long ts = r.GetProperty("ts").GetInt64(), seq = r.GetProperty("seq").GetInt64();
                        if (string.IsNullOrEmpty(id) || id.Length > 64 || string.IsNullOrWhiteSpace(text) || text.Length > MaxText) break;   // invalid: ignored
                        var isNew = ChatStore.AddIncoming(s.Peer, new ChatMsg(id, false, ts, seq, text, "received", Math.Clamp(L(r, "ttl"), 0, 604_800)));
                        await Send(s, new { t = "ack", id });   // the ack is sent again for a repeat, so the sender can stop retrying
                        if (isNew) { Changed?.Invoke(s.Peer); MessageArrived?.Invoke(s.Peer); }
                        break;
                    }
                    case "prof":
                        // the other device's name, photo and kind (Phase 6b). It comes over this authenticated connection, so it is that device and nobody else. ChatProfiles checks and limits everything.
                        if (ChatProfiles.AcceptPeer(s.Peer, S(r, "name"), S(r, "kind"), S(r, "photo"), L(r, "ver"))) Changed?.Invoke(s.Peer);
                        break;
                    case "caps":
                        if (s.PeerCaps == null) s.PeerCaps = ParseCaps(r, "f");   // only the first one counts
                        break;
                    case "vmsg":
                    {
                        // one-view message (Phase 8B): stored like a message but the text is shown only when the person opens it, once (ChatStore.Consume). An older version ignores this frame: it is never shown as a normal message.
                        var id = S(r, "id"); var text = S(r, "text");
                        long ts = L(r, "ts"), seq = L(r, "seq");
                        if (ts < 0 || seq < 0 || string.IsNullOrEmpty(id) || id.Length > 64 || string.IsNullOrWhiteSpace(text) || text.Length > MaxText) break;
                        var isNew = ChatStore.AddIncoming(s.Peer, new ChatMsg(id, false, ts, seq, text, "received", 0, 0, 1));
                        await Send(s, new { t = "ack", id });
                        if (isNew) { Changed?.Invoke(s.Peer); MessageArrived?.Invoke(s.Peer); }
                        break;
                    }
                    case "vseen":
                    {
                        // the other device opened a one-view message of ours. It comes over this authenticated connection, so it is that device and nobody else.
                        var id = S(r, "id");
                        if (string.IsNullOrEmpty(id) || id.Length > 64) break;
                        if (ChatStore.OpenedBySender(s.Peer, id)) Changed?.Invoke(s.Peer);
                        await Send(s, new { t = "vack", id });   // also for a repeat, so the other device can stop telling us
                        break;
                    }
                    case "vack":
                    {
                        var id = S(r, "id");
                        if (!string.IsNullOrEmpty(id) && id.Length <= 64) ChatStore.SeenConfirmed(s.Peer, id);
                        break;
                    }
                    case "hnote":
                        ChatHost.Receive(s.Peer, r);
                        break;
                    case "gstate":
                        ChatHost.ReceiveState(r);
                        break;
                    case "ping":
                        await Send(s, new { t = "pong" });
                        break;
                    case "rkey":
                    {
                        var proof = ChatRelaySecret.Accept(s.Peer, S(r, "k"), out var changed);
                        if (proof != null) await Send(s, new { t = "rkok", h = proof });
                        if (changed) RelayRestart();   // wait in the new room
                        break;
                    }
                    case "rkok":
                        if (ChatRelaySecret.Confirm(s.Peer, S(r, "h"))) RelayRestart();
                        break;
                    case "gmsg": case "gvmsg": case "gtmsg":
                    {
                        var isOv = S(r, "t") == "gvmsg";   // a one-view message in a group (Phase 8C)
                        var isTl = S(r, "t") == "gtmsg";   // a disappearing message in a group (Phase 8D): its timer is part of what is signed and encrypted
                        long ttl = isTl ? L(r, "ttl") : 0;
                        if (isTl && (ttl <= 0 || !GroupTtl.Known(ttl))) break;
                        // group message format 2: the text is ENCRYPTED with the group key ("ct") and the sender signs the ciphertext. A frame without "ct" (the older plain-text
                        // format) or with another version is refused: there is no downgrade and no plain-text group message.
                        string? gid = S(r, "g"), from = S(r, "from"), id = S(r, "id"), ct = S(r, "ct"), sig = S(r, "sig");
                        long ts = L(r, "ts"), seq = L(r, "seq"), ep = L(r, "ep");
                        if (L(r, "v") != GroupMsgVersion || ep < 1 || ep > 1_000_000 || ts < 0 || seq < 0
                            || string.IsNullOrEmpty(gid) || gid.Length > 64 || string.IsNullOrEmpty(from) || from.Length > 64 || string.IsNullOrEmpty(id) || id.Length > 64
                            || string.IsNullOrEmpty(ct) || ct.Length > MaxCt || string.IsNullOrEmpty(sig) || sig.Length > 200) break;
                        var g = ChatGroups.Get(gid); var me = ChatId.DeviceId();
                        if (g == null || !ChatGroups.Intact(g) || from == me || GroupRules.Find(g, me) == null) break;
                        var sm = GroupRules.Find(g, from);
                        if (sm == null || !GroupRules.Can(g, from, GroupAction.SendMessage)) break;
                        var hub = ChatHost.HubOf(g);
                if (!(s.Peer == from || (hub != me && s.Peer == hub))) break;   // only the sender itself, or the owner forwarding to a member
                        var cid = isOv ? "ov:" + id : isTl ? "tl" + ttl + ":" + id : id;   // a one-view message is signed and encrypted under its own tag: it can never become a normal message (or the other way round)
                        if (!ChatId.Verify(ChatId.Unb64(sm.PublicKey), GBytes(gid, from, cid, ts, seq, (int)ep, ct), ChatId.Unb64(sig))) break;
                        if (isOv && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - ts > 8L * 86_400_000) break;   // older than the longest life of a one-view message: never stored again
                        var known = ChatGroupStore.Find(gid, from, id);
                        string text;
                        if (known != null) text = known.Text;   // a repeat: acknowledged again, not decrypted again
                        else
                        {
                            // no key for that key version here (yet): NOT acknowledged, so the next device hands it over again later. Not authentic: dropped.
                            if (ChatGroupKeys.Open(gid, (int)ep, from, cid, ts, seq, ct, out text) != GroupOpen.Ok) break;
                            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxText) break;
                        }
                        var to = me == hub ? g.Members.Where(m => m.Id != me && m.Id != from && Reachable(m.Id)).Select(m => m.Id).ToList() : new List<string>();
                        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        var eff = isOv ? 0 : GroupTtl.Effective(g.TtlMask, ttl);   // the group's policy is applied HERE: a sender cannot keep a message longer than the group allows
                        var isNew = ChatGroupStore.Add(gid, new GMsg(id, from, false, ts, now, seq, text, sig, to, new(), null, null, (int)ep, ct, isOv ? 1 : 0, ttl, eff > 0 ? now + eff * 1000 : 0));
                        await Send(s, new { t = "gack", g = gid, from, id });   // sent again for a repeat, so the sender can stop resending
                        if (hub != me && s.Peer == hub && from != hub)   // a member got a forwarded message: a signed receipt for its sender, through the owner
                            await Send(s, new { t = "grcpt", g = gid, from, id, by = me, sig = ChatId.B64(ChatId.Sign(GRBytes(gid, from, id, me))) });
                        if (isNew) { Changed?.Invoke("g:" + gid); MessageArrived?.Invoke("g:" + gid); if (to.Count > 0) _ = RelayGroup(gid, from, id); }
                        break;
                    }
                    case "gkey":
                    {
                        // a group key from the OWNER of the group, on the owner's own authenticated, encrypted connection. Nothing else can set a key.
                        string? gid = S(r, "g"), key = S(r, "key");
                        long ep = L(r, "ep");
                        if (string.IsNullOrEmpty(gid) || gid.Length > 64 || string.IsNullOrEmpty(key) || key.Length > 100 || ep < 1 || ep > 1_000_000) break;
                        var g = ChatGroups.Get(gid); var me = ChatId.DeviceId();
                        if (g == null || !ChatGroups.Intact(g) || g.OwnerId == me || s.Peer != g.OwnerId || GroupRules.Find(g, me) == null) break;
                        byte[] kb;
                        try { kb = ChatId.Unb64(key); } catch (FormatException) { break; }
                        try { if (kb.Length == 32 && ChatGroupKeys.Accept(gid, (int)ep, kb)) await Send(s, new { t = "gkack", g = gid, ep }); }   // acknowledged only after it is stored
                        finally { CryptographicOperations.ZeroMemory(kb); }
                        Changed?.Invoke("g:" + gid);
                        break;
                    }
                    case "gkack":
                    {
                        string? gid = S(r, "g");
                        long ep = L(r, "ep");
                        if (string.IsNullOrEmpty(gid) || gid.Length > 64 || ep < 1 || ep > 1_000_000) break;
                        var g = ChatGroups.Get(gid);
                        if (g == null || g.OwnerId != ChatId.DeviceId() || GroupRules.Find(g, s.Peer) == null) break;   // only a member of a group this laptop owns
                        ChatGroupKeys.Confirmed(gid, s.Peer, (int)ep);
                        Changed?.Invoke("g:" + gid);
                        break;
                    }
                    case "grcpt":
                    {
                        string? gid = r.GetProperty("g").GetString(), from = r.GetProperty("from").GetString(), id = r.GetProperty("id").GetString(), by = r.GetProperty("by").GetString(), sig = r.GetProperty("sig").GetString();
                        if (string.IsNullOrEmpty(gid) || gid.Length > 64 || string.IsNullOrEmpty(from) || string.IsNullOrEmpty(id) || id.Length > 64 || string.IsNullOrEmpty(by) || by == from || string.IsNullOrEmpty(sig) || sig.Length > 200) break;
                        var g = ChatGroups.Get(gid); var me = ChatId.DeviceId();
                        if (g == null || !ChatGroups.Intact(g) || GroupRules.Find(g, me) == null) break;
                        var bm = GroupRules.Find(g, by);
                        if (bm == null || !ChatId.Verify(ChatId.Unb64(bm.PublicKey), GRBytes(gid, from, id, by), ChatId.Unb64(sig))) break;   // only the member itself can make its receipt
                        if (me == ChatHost.HubOf(g))
                        {
                            if (s.Peer != by || from == me) break;   // the owner hears it from the member itself
                            if (ChatGroupStore.AddReceipt(gid, from, id, by, sig)) _ = ForwardReceipts(gid, from, id);
                        }
                        else if (from == me)
                        {
                            if (s.Peer != ChatHost.HubOf(g)) break;   // the sender hears it from the host
                            if (ChatGroupStore.AddReceipt(gid, me, id, by, sig)) Changed?.Invoke("g:" + gid);
                        }
                        break;
                    }
                    case "gack":
                    {
                        var gid = r.GetProperty("g").GetString(); var from = r.GetProperty("from").GetString(); var id = r.GetProperty("id").GetString();
                        if (string.IsNullOrEmpty(gid) || gid.Length > 64 || string.IsNullOrEmpty(from) || string.IsNullOrEmpty(id)) break;
                        ChatGroupStore.Ack(gid, from, id, s.Peer); Changed?.Invoke("g:" + gid);
                        break;
                    }
                    case "ack":
                    {
                        var id = r.GetProperty("id").GetString();
                        if (!string.IsNullOrEmpty(id)) { Untrack(id); ChatStore.SetStatus(s.Peer, id, "delivered"); Changed?.Invoke(s.Peer); }
                        break;
                    }
                }
            }
        }
        catch { }
        finally
        {
            Orphan(s);   // what was written to this session and never confirmed is sent again at once on the next one
            lock (gate) { if (sessions.TryGetValue(s.Peer, out var cur) && ReferenceEquals(cur, s)) sessions.Remove(s.Peer); }
            s.Close();
            if (Live(s.Peer) == null) FilesInterrupted(s.Peer);
            Changed?.Invoke(s.Peer); Presence?.Invoke(s.Peer);
        }
    }

    // ---- group messages (Phase 3, part 2B). Topology: every member is paired with the OWNER only (that is how it joined), so a member sends to the owner and the owner
    // forwards to the other members. Each message carries the SENDER's signature (made with its device key) over the group, the message and its time: the owner can
    // delay or drop a message, but it cannot change it or write one in somebody else's name. A receiver accepts a message only if: the group is intact and it is a member,
    // the sender is a member who may send messages (the owner's signed state it holds), the signature matches the sender's key from that state, and the connection
    // it came on is the sender itself or (for a member) the group owner. A removed member's later messages fail the member check as soon as the new state arrives.
    // Phase 4: the text of a group message is encrypted with the group key (ChatGroupKeys.cs) and the sender signs the ciphertext, on top of the encrypted connection. The OWNER's
    // device hands messages on and, being a member of the group, holds the key and can read them; a device outside the group cannot. "Delivered" only means the next device confirmed it.
    // The sender signs the CIPHERTEXT (and the key version), so the owner, which forwards messages, can neither change nor invent one. The tag differs from the old plain-text format.
    static byte[] GBytes(string g, string from, string id, long ts, long seq, int ep, string ct) =>
        Encoding.UTF8.GetBytes(string.Join("\n", "moveit-gmsg-v2", g, from, id, ts.ToString(), seq.ToString(), ep.ToString(), ct));

    static string? S(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static long L(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : -1;

    static bool Paired(string id) { var d = ChatDevices.Get(id); return d != null && d.Approved; }
    static bool Reachable(string id) => Paired(id) || ChatHost.ServerPeerKey(id) != null;
    static readonly HashSet<string> ServerPeerFrames = new() { "caps", "ping", "pong", "gmsg", "gvmsg", "gtmsg", "gack", "grcpt", "hnote", "gstate" };

    internal static async Task<bool> SendFrame(string peer, object o)
    {
        try { await Send(await GetSession(peer), o); return true; } catch { return false; }
    }

    internal static async Task<bool> SendOpen(string peer, object o)
    {
        Session? s; lock (gate) sessions.TryGetValue(peer, out s);
        if (s?.Ch == null) return false;
        try { await Send(s, o); return true; } catch { return false; }
    }

    internal static List<string> ConnectedPeers() { lock (gate) return sessions.Keys.ToList(); }

    internal static void GroupChanged(string gid) => Changed?.Invoke("g:" + gid);
    static string Friendly(Exception ex) => ex is InvalidOperationException ? ex.Message : ex is OperationCanceledException ? "The device did not answer in time." : "The connection broke. Try again.";

    public static async Task<string?> SendGroupText(string gid, string text) => (await SendGroupMessage(gid, text)).Error;

    /// a normal group message, with the timer chosen for the group (ChatGroupStore.Timer, kept inside the group's policy). Stored = false: nothing was stored or sent (the person keeps the text).
    /// With a timer the first device it goes to must be connected and understand it; the owner checks that again for every member (an older version is never sent a message it would keep).
    public static async Task<(bool Stored, string? Error)> SendGroupMessage(string gid, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return (false, "Write a message first.");
        if (text.Length > MaxText) return (false, "That message is too long (limit " + MaxText + " characters).");
        var g = ChatGroups.Get(gid); var me = ChatId.DeviceId();
        if (g == null || !ChatGroups.Intact(g) || GroupRules.Find(g, me) == null) return (false, "This group is missing or locked.");
        if (!GroupRules.Can(g, me, GroupAction.SendMessage)) return (false, "You are not allowed to send messages in this group.");
        var hub = ChatHost.HubOf(g);
        var to = me == hub ? g.Members.Where(m => m.Id != me && Reachable(m.Id)).Select(m => m.Id).ToList() : (Reachable(hub) ? new List<string> { hub } : new List<string>());
        if (to.Count == 0) return (false, me == hub ? "No other device of this group is paired here yet." : "This laptop is not paired with the host of the group.");
        var ttl = GroupTtl.Effective(g.TtlMask, ChatGroupStore.Timer(gid));   // a timer the group no longer allows is replaced by the nearest allowed one
        if (ttl > 0 && me != hub)
        {
            try { var s = await GetSession(hub); if (!await PeerHas(s, "gtl1")) return (false, OldTimerText); }
            catch (Exception ex) { return (false, Friendly(ex) + " A message that disappears needs a live connection, so nothing was stored or sent."); }
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var id = ChatId.B64(RandomNumberGenerator.GetBytes(12)); var seq = ChatGroupStore.NextSeq(gid, me);
        var cid = ttl > 0 ? "tl" + ttl + ":" + id : id;   // the timer is part of what is signed and encrypted
        var why = ChatGroupKeys.Encrypt(g, me, cid, now, seq, text, out var ep, out var ct);
        if (why != null) return (false, why);   // without the group key nothing is saved and nothing is sent: there is no plain-text group message
        var m0 = new GMsg(id, me, true, now, now, seq, text, ChatId.B64(ChatId.Sign(GBytes(gid, me, cid, now, seq, ep, ct))), to, new(), null, null, ep, ct, 0, ttl, ttl > 0 ? now + 86_400_000 + ttl * 1000 : 0);   // Exp: the latest it can last; it moves up when everybody has it
        ChatGroupStore.Add(gid, m0);
        Changed?.Invoke("g:" + gid);
        return (true, await DeliverAll(gid, m0));
    }

    /// a one-view message to a group (Phase 8C). Stored = false: nothing was stored or sent (the person keeps the text). The first device it goes to must be connected and must understand it;
    /// the owner checks that again for every member it passes the message to (an older version is never sent it). The sender is not told who opened it.
    public static async Task<(bool Stored, string? Error)> SendGroupOneView(string gid, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return (false, "Write a message first.");
        if (text.Length > MaxText) return (false, "That message is too long (limit " + MaxText + " characters).");
        var g = ChatGroups.Get(gid); var me = ChatId.DeviceId();
        if (g == null || !ChatGroups.Intact(g) || GroupRules.Find(g, me) == null) return (false, "This group is missing or locked.");
        if (!GroupRules.Can(g, me, GroupAction.SendMessage)) return (false, "You are not allowed to send messages in this group.");
        var hub = ChatHost.HubOf(g);
        var to = me == hub ? g.Members.Where(m => m.Id != me && Reachable(m.Id)).Select(m => m.Id).ToList() : (Reachable(hub) ? new List<string> { hub } : new List<string>());
        if (to.Count == 0) return (false, me == hub ? "No other device of this group is paired here yet." : "This laptop is not paired with the host of the group.");
        if (me != hub)
        {
            try { var s = await GetSession(hub); if (!await PeerHas(s, "gov1")) return (false, OldVersionText); }
            catch (Exception ex) { return (false, Friendly(ex) + " A one-view message needs a live connection, so nothing was stored or sent."); }
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var id = ChatId.B64(RandomNumberGenerator.GetBytes(12)); var seq = ChatGroupStore.NextSeq(gid, me);
        var cid = "ov:" + id;
        var why = ChatGroupKeys.Encrypt(g, me, cid, now, seq, text, out var ep, out var ct);
        if (why != null) return (false, why);
        var m0 = new GMsg(id, me, true, now, now, seq, text, ChatId.B64(ChatId.Sign(GBytes(gid, me, cid, now, seq, ep, ct))), to, new(), null, null, ep, ct, 1);
        ChatGroupStore.Add(gid, m0);
        Changed?.Invoke("g:" + gid);
        return (true, await DeliverAll(gid, m0));
    }

    /// hands a message to every device in [To] that has not confirmed it: the same message ID, so a repeat is harmless
    public static async Task<string?> RetryGroup(string gid, string id)
    {
        var m = ChatGroupStore.Find(gid, ChatId.DeviceId(), id);
        return m == null ? null : await DeliverAll(gid, m);
    }

    static async Task<string?> DeliverAll(string gid, GMsg m)
    {
        string? first = null;
        foreach (var r in m.To.Where(x => !m.Acked.Contains(x)).ToList()) first ??= await DeliverGroup(gid, m, r);
        return first;
    }

    static async Task<string?> DeliverGroup(string gid, GMsg m, string peer)
    {
        try
        {
            if (m.Ep < 1 || string.IsNullOrEmpty(m.Ct)) return null;   // saved before group encryption existed: it is never sent in plain text
            var s = await GetSession(peer);
            if (m.View != 0 && !await PeerHas(s, "gov1")) return OldVersionText;   // an older version would never show it: it is not sent
            if (m.View == 0 && m.Ttl > 0 && !await PeerHas(s, "gtl1")) return OldTimerText;   // an older version would keep it: it is not sent
            if (m.View == 0 && m.Ttl > 0) { await Send(s, new { t = "gtmsg", v = GroupMsgVersion, g = gid, from = m.From, id = m.Id, seq = m.Seq, ts = m.Ts, ep = m.Ep, ct = m.Ct, sig = m.Sig, ttl = m.Ttl }); return null; }
            await Send(s, new { t = m.View != 0 ? "gvmsg" : "gmsg", v = GroupMsgVersion, g = gid, from = m.From, id = m.Id, seq = m.Seq, ts = m.Ts, ep = m.Ep, ct = m.Ct, sig = m.Sig });
            return null;
        }
        catch (Exception ex) { return Friendly(ex); }
    }

    // the owner passes a message it received on to the other members (never back to the sender)
    static async Task RelayGroup(string gid, string from, string id)
    {
        var m = ChatGroupStore.Find(gid, from, id);
        if (m != null) await DeliverAll(gid, m);
    }

    // A signed receipt: "[by] received message [id] of [from] in group [g]". A member sends it to the owner, the owner passes it on to the sender, who checks the signature with
    // the member's key from the group state: the owner cannot say that a member got a message when it did not. Without receipts a member would only know the owner got it.
    static byte[] GRBytes(string g, string from, string id, string by) => Encoding.UTF8.GetBytes(string.Join("\n", "moveit-grcpt-v1", g, from, id, by));

    static async Task<bool> SendReceipt(string to, string gid, string from, string id, string by, string sig)
    {
        try
        {
            var s = await GetSession(to);
            await Send(s, new { t = "grcpt", g = gid, from, id, by, sig });
            ChatGroupStore.MarkForwarded(gid, from, id, by);
            return true;
        }
        catch { return false; }
    }

    static async Task ForwardReceipts(string gid, string from, string id)
    {
        var m = ChatGroupStore.Find(gid, from, id);
        if (m?.Rcpt == null) return;
        foreach (var kv in m.Rcpt.ToList()) if (!(m.Fwd?.Contains(kv.Key) ?? false)) await SendReceipt(from, gid, from, id, kv.Key, kv.Value);
    }

    // after a failed connect: wait before the next try. Page open: 1, 2, 4, 8, 15, 30 s (capped, +-10 % jitter); page closed or in the background: 15 s growing to 5 minutes, as before.
    // The numbers live in ChatTransportPolicy.ReconnectDelayMs (pure, tested). A success removes the entry (the next failure starts at 1 again).
    static void BackoffFail(string peer)
    {
        bool open; lock (gate) open = pageOpen;
        lock (backoff) { var f = (backoff.TryGetValue(peer, out var o) ? o.Fails : 0) + 1; backoff[peer] = (f, Environment.TickCount64 + ChatTransportPolicy.ReconnectDelayMs(f, open, Random.Shared.NextDouble())); }
    }

    static async Task Keepalive(Session s)
    {
        while (!s.Dead)
        {
            await Task.Delay(ChatTransportPolicy.KeepalivePingMs);   // ping about every 12 s (no wire change: ping and pong frames already exist)
            if (s.Dead) break;
            if (Environment.TickCount64 - s.Started > SessionMaxMs) { s.Close(); break; }   // session expiry: the next message connects again with new keys
            if (Environment.TickCount64 - s.LastRx > ChatTransportPolicy.DeadAfterMs) { s.Close(); break; }   // silent for 30 s: the network changed or the device sleeps. The loop ends, the device shows as not connected (and the page, if open, connects again by itself).
            try { await Send(s, new { t = "ping" }); } catch { s.Close(); break; }
        }
    }

    static List<string> DueBackoffPeers()
    {
        var now = Environment.TickCount64;
        lock (backoff) return backoff.Where(kv => now >= kv.Value.Next && !flushing.Contains(kv.Key)).Select(kv => kv.Key).ToList();
    }

    // ---- Prewarm (Fast Start). While the chat page is open, an authenticated session to every approved device is opened BEFORE anyone sends, visible devices (seen most recently) first,
    // at most ChatTransportPolicy.PrewarmParallel at a time. It is the same Connect as a send (the same race, the same handshake, the same rules): remote and relay only while Global is armed and
    // the device allowed, so with remote access off it never touches the internet. A device that does not answer is tried again on the page-open schedule (1 s ... 30 s, jitter), never in a tight loop.
    // It stops with the page (LeavePage / Stop cancel the token) and nothing is prewarmed while the page is closed or backgrounded (the conservative schedule stays).
    static readonly Dictionary<string, (int Fails, long Next)> warm = new();
    static readonly HashSet<string> warming = new();
    static List<string> warmCandidates = new();

    static void WarmReset() { lock (warm) warm.Clear(); lock (backoff) backoff.Clear(); }   // the network or the remote setup changed: try again now instead of waiting out an old delay

    /// a conversation was opened: connect to that device first (the page-wide prewarm picks up the rest on the next beat)
    public static void Prewarm(string peer)
    {
        CancellationToken tok; lock (gate) { if (!pageOpen || cts == null || warmCts == null) return; tok = warmCts.Token; }
        lock (warm) { if (!warming.Add(peer)) return; warm.Remove(peer); }
        _ = Task.Run(() => Warm(peer, tok));
    }

    static void PrewarmTick(int tick, CancellationToken ct)
    {
        CancellationToken tok; lock (gate) { if (!pageOpen || warmCts == null) return; tok = warmCts.Token; }
        if (ct.IsCancellationRequested || tok.IsCancellationRequested) return;
        if (tick % 5 == 1 || warmCandidates.Count == 0) warmCandidates = ChatDevices.All().Where(d => d.Approved).OrderByDescending(d => d.LastSeen).Select(d => d.Id).ToList();
        var now = Environment.TickCount64;
        foreach (var peer in warmCandidates)
        {
            lock (gate) { if (sessions.ContainsKey(peer)) continue; }
            lock (warm)
            {
                if (warming.Count >= ChatTransportPolicy.PrewarmParallel) return;
                if (warming.Contains(peer) || (warm.TryGetValue(peer, out var w) && now < w.Next)) continue;
                warming.Add(peer);
            }
            var p = peer;
            _ = Task.Run(() => Warm(p, tok));
        }
    }

    static async Task Warm(string peer, CancellationToken ct)
    {
        try { await GetSession(peer, ct); lock (warm) warm.Remove(peer); }
        catch { lock (warm) { var f = (warm.TryGetValue(peer, out var o) ? o.Fails : 0) + 1; warm[peer] = (f, Environment.TickCount64 + ChatTransportPolicy.ReconnectDelayMs(f, true, Random.Shared.NextDouble())); } }
        finally { lock (warm) warming.Remove(peer); }
    }

    // Offline queue: a message that could not be delivered (or was never confirmed) is sent again by itself while the chat page is open: when the device connects,
    // and otherwise on the backoff schedule (page open: 1 s growing to 30 s; page closed: 15 s growing to 5 minutes). Only messages younger than 24 hours; older ones wait for the Retry button. The same ID makes a repeat harmless.
    static async Task FlushLoop(CancellationToken ct)
    {
        var tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); } catch { break; }   // a one-second beat: the fast reconnect steps (1 s, 2 s ...) need it. The costly work below still runs every 5 s / 10 s as before.
            tick++;
            if (tick % 10 == 0) try { NetworkChanged(); } catch { }   // every 10 seconds: a second check, in case Windows did not report a network change
            try { PrewarmTick(tick, ct); } catch { }   // page open: connect to the approved devices before anyone sends (Fast Start)
            try { ProbeTick(); } catch { }   // page open, on a Global link: is the Local path back? (Local first)
            if (tick % 5 == 0) await ChatHost.Tick();
            foreach (var peer in (tick % 5 == 0 ? ChatStore.PeersWithPending().Union(ChatGroupStore.PendingPeers()).Union(ChatGroupKeys.PendingPeers()).ToList() : DueBackoffPeers()))   // also devices that still wait for a group key. Between the full looks only the devices whose wait is over (memory only, cheap)
            {
                if (ct.IsCancellationRequested) break;
                var dev = ChatDevices.Get(peer);
                if ((dev != null && dev.Approved) || ChatHost.ServerPeerKey(peer) != null) await FlushPeer(peer, false);
            }
        }
    }

    // the owner hands the group keys that [peer] still lacks to it, over that device's own encrypted connection (never over anything else). false = it could not be sent (it is tried again).
    static async Task<bool> SendKeys(string peer)
    {
        try
        {
            var me = ChatId.DeviceId();
            foreach (var g in ChatGroups.All().Where(x => x.OwnerId == me && GroupRules.Find(x, peer) != null))
            {
                if (!ChatGroups.Intact(g) || !ChatGroupKeys.OwnerSync(g, null)) continue;
                var p = ChatGroupKeys.Pending(g, peer);
                try
                {
                    foreach (var (ep, key) in p)
                    {
                        var s = await GetSession(peer);
                        await Send(s, new { t = "gkey", g = g.Id, ep, key = ChatId.B64(key) });
                    }
                }
                finally { foreach (var x in p) CryptographicOperations.ZeroMemory(x.Key); }
            }
            return true;
        }
        catch { return false; }
    }

    static async Task FlushPeer(string peer, bool now)
    {
        lock (backoff)
        {
            if (!now && backoff.TryGetValue(peer, out var b) && Environment.TickCount64 < b.Next) return;
            if (!flushing.Add(peer)) return;   // one flush per device at a time
        }
        try
        {
            if (!await SendKeys(peer)) { BackoffFail(peer); return; }   // group keys first: the messages that follow need them
            var again = now ? TakeResend(peer) : Array.Empty<string>();   // a session is ready: what failed or was left on a closed one goes out NOW (same IDs: a repeat is ignored by the other device)
            foreach (var m in now ? ChatStore.PendingNow(peer, again) : ChatStore.Pending(peer))   // oldest first: the order stays
            {
                var err = await Retry(peer, m.Id);
                if (err != null)
                {
                    BackoffFail(peer);
                    return;
                }
            }
            foreach (var id in ChatStore.PendingSeen(peer))   // one-view messages opened here: the sender is told again
            {
                if (!await NotifyViewed(peer, id)) { BackoffFail(peer); return; }
            }
            foreach (var (gid, gm) in ChatGroupStore.Pending(peer))   // group messages that still wait for this device
            {
                var err = await DeliverGroup(gid, gm, peer);
                if (err != null) { BackoffFail(peer); return; }
            }
            foreach (var (gid, gm, by) in ChatGroupStore.PendingReceipts(peer))   // receipts that still wait to be passed on to this device
            {
                if (gm.Rcpt != null && gm.Rcpt.TryGetValue(by, out var rs) && !await SendReceipt(peer, gid, gm.From, gm.Id, by, rs)) { BackoffFail(peer); return; }
            }
            lock (backoff) backoff.Remove(peer);
        }
        finally { lock (backoff) flushing.Remove(peer); }
    }

    /// null = written to the connection (the status becomes "delivered" when the other device confirms), otherwise a readable reason (the message stays, marked failed)
    public static async Task<string?> SendText(string peer, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return "Write a message first.";
        if (text.Length > MaxText) return "That message is too long (limit " + MaxText + " characters).";
        var dev = ChatDevices.Get(peer);
        if (dev == null || !dev.Approved) return "This device is not paired.";
        var m = ChatStore.AddMine(peer, text);
        Changed?.Invoke(peer);
        return await Deliver(peer, m);
    }

    /// a one-view message to send (Phase 8B). null = written to the connection, otherwise a readable reason (the message stays, marked failed)
    /// Stored = false: nothing was stored or sent (the person keeps the text). A one-view message needs a live connection to a device that is known to understand it,
    /// so it is never put in a waiting queue for a device that might show it as an ordinary message or never show it at all.
    public static async Task<(bool Stored, string? Error)> SendOneView(string peer, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return (false, "Write a message first.");
        if (text.Length > MaxText) return (false, "That message is too long (limit " + MaxText + " characters).");
        var dev = ChatDevices.Get(peer);
        if (dev == null || !dev.Approved) return (false, "This device is not paired.");
        try
        {
            var s = await GetSession(peer);
            if (!await PeerHas(s, "ov1")) return (false, OldVersionText);
        }
        catch (Exception ex)
        {
            return (false, (ex is InvalidOperationException ? ex.Message : ex is OperationCanceledException ? "The device did not answer in time." : "The connection broke.") + " A one-view message needs a live connection, so nothing was stored or sent.");
        }
        var m = ChatStore.AddMineOneView(peer, text);
        Changed?.Invoke(peer);
        return (true, await Deliver(peer, m));
    }

    /// tells the sender that a one-view message was opened here (the text is already erased here). false = not told yet: it is tried again when the device connects.
    public static async Task<bool> NotifyViewed(string peer, string id)
    {
        try { var s = await GetSession(peer); await Send(s, new { t = "vseen", id }); return true; }
        catch { return false; }
    }

    /// sends a failed message again with the SAME ID: the other device ignores it if it had arrived after all
    public static async Task<string?> Retry(string peer, string id)
    {
        var m = ChatStore.Find(peer, id);
        if (m == null || !m.Mine || m.Status == "delivered") return null;
        ChatStore.SetStatus(peer, id, "sending"); Changed?.Invoke(peer);
        return await Deliver(peer, m);
    }

    static async Task<string?> Deliver(string peer, ChatMsg m)
    {
        try
        {
            var s = await GetSession(peer);
            if (m.View == 1 && !await PeerHas(s, "ov1")) { ChatStore.SetStatus(peer, m.Id, "failed"); Changed?.Invoke(peer); return OldVersionText; }   // never sent to a version that does not know it
            if (m.View == 1) await Send(s, new { t = "vmsg", id = m.Id, seq = m.Seq, ts = m.Ts, text = m.Text });   // never sent as a normal message
            else await Send(s, new { t = m.Ttl > 0 ? "tmsg" : "msg", id = m.Id, seq = m.Seq, ts = m.Ts, text = m.Text, ttl = m.Ttl });
            Track(m.Id, peer, s);   // written to this session: if it ends before the confirmation comes, the message goes out again at once on the next one
            ChatStore.SetStatus(peer, m.Id, "sent");
            Changed?.Invoke(peer);
            return null;
        }
        catch (Exception ex)
        {
            ChatStore.SetStatus(peer, m.Id, "failed");
            Changed?.Invoke(peer);
            return ex is InvalidOperationException ? ex.Message : ex is OperationCanceledException ? "The device did not answer in time." : "The connection broke. Try again.";
        }
    }
}
