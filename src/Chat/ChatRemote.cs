using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace MoveIt;

// Local Chat, optional remote connection (Phase 9B, hardened in 9B+). OFF by default, and nothing is ever sent to the internet while it is off: the chat only talks to private (local) addresses.
// When the person turns it on, a paired device can reach this chat from OUTSIDE the local network, but only a device that was allowed one by one, and only through an address the person typed
// (for example a router port-forward or a VPN address): Move It does not search the internet and does not use a server of its own. Everything stays end-to-end encrypted: the same signed
// handshake and the same encrypted channel as on the local network, so the network in between sees only encrypted data (it can see that a connection exists, and between which addresses).
// Turning it off is the revoke: remote chats are closed at once and the remote addresses (and the relay address) are forgotten.
// A device behind a router without port-forwarding is reachable only through a relay the person runs (Phase 9C, ChatEngineRelay.cs and tools/relay) or a VPN.
//
// Hardening (9B+), so an open router port stays as small a risk as possible:
//  - Remote access switches itself OFF after a time the person picks (15 minutes ... 24 hours). It never stays on without a decision. When it ends by time, the allowed devices are kept
//    (turning it on again brings them back), but nobody can connect remotely until then. Turning it off by hand forgets them.
//  - Files over remote are a separate switch, OFF every time remote access is turned on: a large file over the internet is slow and uses mobile data.
//  - A remote connection from a device that is not allowed gets no answer at all (not even a signed hello), so the port does not tell a stranger which devices are paired here.
//  - Remote handshakes have their own few slots and a short time limit, so they can never use up the slots that local chat needs; at most MaxRemoteSessions remote chats are open at once.
//  - An address that fails the handshake 5 times in 10 minutes is blocked for 15 minutes. Besides, at most 10 connection tries per minute are taken from one address.
//
// One-tap Global (Phase 11): GoGlobal arms remote access AND allows one device in the same step, with the address or relay that is already known (kept after an expiry, or - only when the person
// chose "Remember this address" - kept in a sealed copy). It never arms without a usable setup: when nothing is known it returns NeedsSetup and the UI shows ONE compact sheet instead.
// Nothing here weakens the rules above: the duration is bounded, files over remote and UPnP are OFF after every arm, turning Global off is still the revoke (peers and relay forgotten).
// The per-conversation mode (Local / Global / Auto), the remembered duration, the optional remembered setup and the last transport that worked are saved in the same sealed file (ChatVault).
public static class ChatRemote
{
    public const int DefaultPort = 50621;
    public const int DefaultRelayPort = 50622;
    public const int MaxRemoteSessions = 8;
    public const int DefaultMinutes = 60;
    public static readonly (string Label, int Minutes)[] Durations = { ("15 minutes", 15), ("1 hour", 60), ("8 hours", 480), ("24 hours", 1440) };

    sealed class State
    {
        public bool Enabled { get; set; }
        public long Until { get; set; }   // when remote access switches itself off (Unix time in milliseconds, 0 = not set)
        public bool Files { get; set; }   // files may move over remote access
        public bool Upnp { get; set; }   // the router is asked to open the chat port by itself (Phase 9D)
        public string Relay { get; set; } = "";   // the relay server the person runs (host:port), "" = none (Phase 9C)
        public Dictionary<string, string> Peers { get; set; } = new();
        public string DefaultMode { get; set; } = "auto";   // Phase 11: the mode of a conversation that has none of its own (Local / Global / Auto)
        public Dictionary<string, string> Modes { get; set; } = new();   // the mode of one conversation (device ID -> "local" / "global" / "auto")
        public int LastMinutes { get; set; }   // the duration the person picked last (0 = none: 60 minutes); Renew uses it
        public bool Remember { get; set; }   // "Remember this address": a sealed copy of the setup that survives turning Global off. It only prefills; it allows nothing by itself.
        public Dictionary<string, string> Saved { get; set; } = new();   // remembered address per device (only while Remember is on)
        public string SavedRelay { get; set; } = "";   // remembered relay (only while Remember is on)
        public Dictionary<string, string> Last { get; set; } = new();   // the transport that won last time per device ("local" / "remote" / "relay"): tried first next time
    }
    static readonly object gate = new();
    static State? cache;
    static System.Threading.Timer? timer;
    static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "remote.json");
    public static event Action? Changed;

    static ChatRemote() { try { lock (gate) Arm(Load()); } catch { } }

    // the lock must be held
    static State Load()
    {
        if (cache != null) return cache;
        try
        {
            var json = ChatVault.ReadText(FilePath, "remote", "state", out var legacy);   // Phase 10A+: sealed like the saved messages (addresses and the relay are private)
            cache = json == null ? new() : JsonSerializer.Deserialize<State>(json) ?? new();
            if (legacy) { try { Save(cache); } catch { } }   // plain text from an earlier version: saved again, sealed
        }
        catch (ChatVaultLockedException) { cache = new(); }   // locked: remote access stays OFF, nothing is written, the file stays as it is
        catch { cache = new(); try { File.Move(FilePath, FilePath + ".bad", true); } catch { } }   // damaged or changed: kept, remote access stays OFF
        return cache;
    }

    static Action<string>? saveHook;   // tests only (TestSandbox): takes the place of the sealed file, so a selftest never touches the real state

    static void Save(State s)
    {
        var json = JsonSerializer.Serialize(s);
        if (saveHook != null) { saveHook(json); return; }
        ChatVault.WriteText(FilePath, "remote", "state", json);
    }

    /// tests only: an empty in-memory state whose saves go to [save] (it may throw, to test a failed save). Disposing puts the real state back.
    internal static IDisposable TestSandbox(Action<string> save)
    {
        State? prevCache; Action<string>? prevHook;
        lock (gate) { prevCache = cache; prevHook = saveHook; cache = new(); saveHook = save; timer?.Dispose(); timer = null; }
        return new Sandbox(() => { lock (gate) { cache = prevCache; saveHook = prevHook; timer?.Dispose(); timer = null; if (cache != null) Arm(cache); } });
    }
    sealed class Sandbox : IDisposable { readonly Action end; public Sandbox(Action e) { end = e; } public void Dispose() => end(); }

    // the lock must be held. Ends remote access when its time is over (the allowed devices are kept).
    static State Current(out bool expired)
    {
        var s = Load(); expired = false;
        if (s.Enabled && s.Until > 0 && NowMs >= s.Until)
        {
            s.Enabled = false; s.Files = false; s.Upnp = false; s.Until = 0; expired = true;
            try { Save(s); } catch { }
        }
        return s;
    }

    static T Read<T>(Func<State, T> f)
    {
        T r; bool expired;
        lock (gate) { r = f(Current(out expired)); }
        if (expired) _ = Task.Run(() => Changed?.Invoke());   // closes the remote chats that were open
        return r;
    }

    // the lock must be held
    static void Arm(State s)
    {
        timer?.Dispose(); timer = null;
        if (!s.Enabled || s.Until <= 0) return;
        long due = Math.Max(1000, s.Until - NowMs + 500);
        timer = new System.Threading.Timer(_ => { Read(x => x.Enabled); }, null, due, Timeout.Infinite);
    }

    public static bool Enabled => Read(s => s.Enabled);

    /// how long remote access still stays on (0 when it is off)
    public static long RemainingMs => Read(s => s.Enabled && s.Until > 0 ? Math.Max(0L, s.Until - NowMs) : 0L);

    public static string RemainingText()
    {
        var m = (RemainingMs + 59_999) / 60_000;
        if (m <= 0) return "";
        return m >= 120 ? (m / 60) + " hours left" : m >= 60 ? "1 hour " + (m - 60) + " min left" : m + " min left";
    }

    /// turning it OFF is the revoke: every allowed device and every remote address is forgotten, and remote chats are closed.
    /// Turning it ON starts the timer (it switches itself off after [minutes]) and files over remote start OFF.
    public static void SetEnabled(bool on, int minutes = DefaultMinutes)
    {
        lock (gate)
        {
            var s = Load(); s.Enabled = on; s.Files = false; s.Upnp = false;   // files over remote and the automatic router port start OFF every time
            if (on) { s.Until = NowMs + Math.Clamp(minutes, 1, 1440) * 60_000L; s.LastMinutes = Math.Clamp(minutes, 1, 1440); }
            else { s.Until = 0; s.Peers.Clear(); s.Relay = ""; foreach (var k in s.Last.Where(x => x.Value != "local").Select(x => x.Key).ToList()) s.Last.Remove(k); }   // the revoke: nothing stays allowed (a remembered setup, if the person chose one, is only a prefill)
            try { Save(s); }
            catch
            {
                // the new state could not be saved (for example the key is locked). Turning ON then does NOT stay on in memory: remote access is never open without a saved, sealed record.
                // Turning OFF stays off in memory (never fail open); the person gets the error and the file may still say "on" until it can be saved.
                if (on) { s.Enabled = false; s.Files = false; s.Upnp = false; s.Until = 0; }
                Arm(s);
                Changed?.Invoke();
                throw;
            }
            Arm(s);
        }
        Changed?.Invoke();
    }

    /// may files move over remote access? (separate from chat, off by default)
    public static bool FilesAllowed => Read(s => s.Enabled && s.Files);

    public static void SetFiles(bool on)
    {
        lock (gate)
        {
            var s = Current(out _);
            if (!s.Enabled) throw new InvalidOperationException("Turn remote access on first.");
            var before = s.Files; s.Files = on;
            try { Save(s); } catch { if (on) s.Files = before; throw; }   // a switch that opens something never stays open in memory when it could not be saved
        }
    }

    /// may the router be asked to open the chat port by itself (UPnP, Phase 9D)? Separate switch, OFF every time remote access is turned on.
    public static bool Upnp => Read(s => s.Enabled && s.Upnp);

    public static void SetUpnp(bool on)
    {
        lock (gate)
        {
            var s = Current(out _);
            if (!s.Enabled) throw new InvalidOperationException("Turn remote access on first.");
            var before = s.Upnp; s.Upnp = on;
            try { Save(s); } catch { if (on) s.Upnp = before; throw; }
        }
        Changed?.Invoke();
    }

    /// may this device connect from outside the local network? (remote is on AND the device was allowed)
    public static bool Allows(string peer) => Read(s => s.Enabled && s.Peers.ContainsKey(peer));

    /// the address typed for this device ("" = allowed to connect to us, but we have no address to reach it), or null when it is not allowed
    public static string? Endpoint(string peer) => Read<string?>(s => s.Peers.TryGetValue(peer, out var e) ? e : null);

    /// host or host:port (a name, an IPv4 address or [IPv6]:port). null = not valid.
    public static (string Host, int Port)? Parse(string text, int defaultPort = DefaultPort)
    {
        text = (text ?? "").Trim();
        if (text.Length is 0 or > 253 || text.Any(c => char.IsWhiteSpace(c) || c == '/' || c == '\\' || c == '@' || char.IsControl(c))) return null;
        string host = text; var port = defaultPort;
        if (text.StartsWith('['))
        {
            var end = text.IndexOf(']');
            if (end < 2) return null;
            host = text.Substring(1, end - 1);
            if (end + 1 < text.Length) { if (text[end + 1] != ':' || !int.TryParse(text.AsSpan(end + 2), out port)) return null; }
        }
        else if (text.Count(c => c == ':') == 1)
        {
            var i = text.IndexOf(':'); host = text.Substring(0, i);
            if (!int.TryParse(text.AsSpan(i + 1), out port)) return null;
        }
        if (host.Length == 0 || port is < 1 or > 65535) return null;
        if (IPAddress.TryParse(host, out var ip)) { if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return null; }
        else if (!host.All(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-')) return null;
        return (host, port);
    }

    // ---- relay (Phase 9C): a server the person runs (tools/relay/moveit-relay.js). Both devices connect OUT to it; it only copies encrypted bytes. Works only while remote access is on. ----

    /// the relay address typed by the person ("" = none, or remote access is off)
    public static string Relay => Read(s => s.Enabled ? s.Relay : "");

    public static (string Host, int Port)? ParseRelay(string text) => Parse(text, DefaultRelayPort);

    public static void SetRelay(string address)
    {
        address = (address ?? "").Trim();
        if (address.Length > 0 && ParseRelay(address) == null) throw new InvalidOperationException("Enter an address like relay.example.com:" + DefaultRelayPort + ".");
        lock (gate)
        {
            var s = Current(out _);
            if (!s.Enabled) throw new InvalidOperationException("Turn remote access on first.");
            var before = s.Relay; var savedBefore = s.SavedRelay; s.Relay = address;
            if (s.Remember && address.Length > 0) s.SavedRelay = address;
            try { Save(s); } catch { if (address.Length > 0) { s.Relay = before; s.SavedRelay = savedBefore; } throw; }
        }
        Changed?.Invoke();
    }

    /// the devices allowed for remote access (they get a place to wait on the relay)
    public static List<string> AllowedPeers() => Read(s => s.Enabled ? s.Peers.Keys.ToList() : new List<string>());

    /// allows [peer] and saves its address (empty = allow it to connect to us without an address for it). Throws when the address is not valid or remote access is off.
    public static void Allow(string peer, string address)
    {
        address = (address ?? "").Trim();
        if (address.Length > 0 && Parse(address) == null) throw new InvalidOperationException("Enter an address like name.example.com:50621 or 203.0.113.5:50621.");
        lock (gate)
        {
            var s = Current(out _);
            if (!s.Enabled) throw new InvalidOperationException("Turn remote access on first.");
            var had = s.Peers.TryGetValue(peer, out var before); s.Peers[peer] = address;
            var hadSaved = s.Saved.TryGetValue(peer, out var savedBefore);
            if (s.Remember && address.Length > 0) s.Saved[peer] = address;   // only when the person chose "Remember this address"
            try { Save(s); } catch { if (had) s.Peers[peer] = before!; else s.Peers.Remove(peer); if (hadSaved) s.Saved[peer] = savedBefore!; else s.Saved.Remove(peer); throw; }   // a device is not allowed from outside unless that was saved
        }
        Changed?.Invoke();
    }

    public static void Stop(string peer)
    {
        lock (gate) { var s = Load(); var a = s.Peers.Remove(peer); var b = s.Saved.Remove(peer); if (a || b) Save(s); }   // "Stop allowing" also forgets the remembered address of this device
        Changed?.Invoke();
    }

    // ---- Phase 11: one-tap Global, modes, the optional remembered setup ----

    public enum GoGlobalResult { Armed, NeedsSetup }

    /// the arming state as the pure policy sees it (for the countdown text and the tests)
    public static ChatArmState ArmState => Read(s => new ChatArmState(s.Enabled, s.Until));

    /// "Global on · 58 min left" or "Global off"
    public static string CountdownText() => ChatTransportPolicy.CountdownText(ArmState, NowMs);

    /// the duration of the next arm: what the person picked last (the dialog or the strip), 60 minutes until they pick another. The button says it ("Turn on (1 hour)").
    public static int ArmMinutes => Read(s => s.LastMinutes > 0 ? s.LastMinutes : DefaultMinutes);

    public static string DurationLabel(int minutes) => Durations.Where(x => x.Minutes == minutes).Select(x => x.Label).FirstOrDefault() ?? (minutes % 60 == 0 ? minutes / 60 + (minutes == 60 ? " hour" : " hours") : minutes + " minutes");

    /// the address (or relay) that would be used for [peer] if Global were armed now. address "" + relay "" = nothing is known.
    public static (string Address, string Relay) KnownSetup(string peer) => Read(s =>
    {
        var addr = s.Peers.TryGetValue(peer, out var e) && e.Length > 0 ? e : (s.Remember && s.Saved.TryGetValue(peer, out var sv) ? sv : "");
        var relay = s.Relay.Length > 0 ? s.Relay : (s.Remember ? s.SavedRelay : "");
        return (addr, relay);
    });

    /// ONE tap: arm remote access (when it is off) for [minutes] (0 = the remembered duration) and allow [peer] in the same step, with the address or relay that is already known.
    /// Nothing is armed unless a usable setup exists: NeedsSetup means "show the compact sheet". A failure after arming turns it off again (never half-open).
    public static GoGlobalResult GoGlobal(string peer, int minutes = 0)
    {
        var (addr, relay) = KnownSetup(peer);
        if (addr.Length == 0 && relay.Length == 0) return GoGlobalResult.NeedsSetup;
        if (minutes <= 0) minutes = ArmMinutes;
        var armedHere = false;
        try
        {
            if (!Enabled) { SetEnabled(true, minutes); armedHere = true; }
            if (Endpoint(peer) == null) Allow(peer, addr);   // a kept or remembered address; with only a relay the device is allowed without an address
            else if (addr.Length > 0 && Endpoint(peer)!.Length == 0) Allow(peer, addr);
            if (Relay.Length == 0 && relay.Length > 0) SetRelay(relay);
        }
        catch { if (armedHere) { try { SetEnabled(false); } catch { } } throw; }
        return GoGlobalResult.Armed;
    }

    /// the compact sheet's Save, ALL OR NOTHING: arm (when off), allow [peer] with [address], set [relay] and apply [remember] in one step, saved once.
    /// Either may be empty, not both. Throws a readable reason. On ANY failure (a bad value, a locked vault, a save error) the whole state goes back to exactly what it was before the call
    /// (in memory, and saved again best effort), so Cancel afterwards can never leave Global armed or the device allowed.
    public static void ArmWithSetup(string peer, string address, string relay, bool remember, int minutes = 0)
    {
        address = (address ?? "").Trim(); relay = (relay ?? "").Trim();
        if (address.Length == 0 && relay.Length == 0) throw new InvalidOperationException("Type an address or a relay first.");
        if (address.Length > 0 && Parse(address) == null) throw new InvalidOperationException("Enter an address like name.example.com:50621 or 203.0.113.5:50621.");
        if (relay.Length > 0 && ParseRelay(relay) == null) throw new InvalidOperationException("Enter a relay like relay.example.com:" + DefaultRelayPort + ".");
        if (minutes <= 0) minutes = ArmMinutes;
        minutes = Math.Clamp(minutes, 1, 1440);
        lock (gate)
        {
            var s = Current(out _);
            var (en, until, files, upnp, last) = (s.Enabled, s.Until, s.Files, s.Upnp, s.LastMinutes);
            var (peers, saved, rel, savedRel, rem) = (new Dictionary<string, string>(s.Peers), new Dictionary<string, string>(s.Saved), s.Relay, s.SavedRelay, s.Remember);
            try
            {
                if (!s.Enabled) { s.Enabled = true; s.Files = false; s.Upnp = false; s.Until = NowMs + minutes * 60_000L; s.LastMinutes = minutes; }   // files over Global and UPnP start OFF after every arm
                s.Peers[peer] = address;
                if (relay.Length > 0) s.Relay = relay;
                s.Remember = remember;
                if (remember) { foreach (var kv in s.Peers) if (kv.Value.Length > 0) s.Saved[kv.Key] = kv.Value; if (s.Relay.Length > 0) s.SavedRelay = s.Relay; }
                else { s.Saved.Clear(); s.SavedRelay = ""; }   // Forget: nothing of the setup stays on this laptop
                Save(s);
            }
            catch
            {
                s.Enabled = en; s.Until = until; s.Files = files; s.Upnp = upnp; s.LastMinutes = last;
                s.Peers.Clear(); foreach (var kv in peers) s.Peers[kv.Key] = kv.Value;
                s.Saved.Clear(); foreach (var kv in saved) s.Saved[kv.Key] = kv.Value;
                s.Relay = rel; s.SavedRelay = savedRel; s.Remember = rem;
                Arm(s);
                try { Save(s); } catch { }   // best effort: memory is already back, and memory is what decides
                throw;
            }
            Arm(s);
        }
        Changed?.Invoke();
    }

    /// after an expiry: arm again for the same duration (peers and the relay were kept). Explicit, one tap; files over remote and UPnP start OFF again.
    public static void Renew() => SetEnabled(true, ArmMinutes);

    public static ChatLinkMode DefaultMode => Read(s => ChatTransportPolicy.ParseMode(s.DefaultMode));
    public static ChatLinkMode ModeOf(string peer) => Read(s => ChatTransportPolicy.ParseMode(s.Modes.TryGetValue(peer, out var m) ? m : s.DefaultMode));

    /// a mode is a preference, not a permission: it never arms anything. It stays in memory even when it could not be saved (a locked vault).
    public static void SetMode(string peer, ChatLinkMode mode)
    {
        lock (gate)
        {
            var s = Current(out _);
            if (ChatTransportPolicy.ParseMode(s.Modes.TryGetValue(peer, out var m) ? m : s.DefaultMode) == mode && s.Modes.ContainsKey(peer)) return;
            s.Modes[peer] = ChatTransportPolicy.ModeName(mode);
            try { Save(s); } catch { }
        }
        Changed?.Invoke();
    }

    public static void SetDefaultMode(ChatLinkMode mode)
    {
        lock (gate) { var s = Current(out _); s.DefaultMode = ChatTransportPolicy.ModeName(mode); try { Save(s); } catch { } }
        Changed?.Invoke();
    }

    /// "Remember this address": keeps a sealed copy of the allowed addresses and the relay so that Go Global is one tap even after Global was turned off. OFF by default.
    public static bool RememberSetup => Read(s => s.Remember);

    public static void SetRemember(bool on)
    {
        lock (gate)
        {
            var s = Current(out _);
            s.Remember = on;
            if (on) { foreach (var kv in s.Peers) if (kv.Value.Length > 0) s.Saved[kv.Key] = kv.Value; if (s.Relay.Length > 0) s.SavedRelay = s.Relay; }
            else { s.Saved.Clear(); s.SavedRelay = ""; }   // Forget: nothing of the setup stays on this laptop
            try { Save(s); } catch { if (on) { s.Remember = false; s.Saved.Clear(); s.SavedRelay = ""; } throw; }   // not saved: it is not remembered either
        }
        Changed?.Invoke();
    }

    /// the transport that won last time for [peer] (None = unknown). Sealed with the rest, so it is never plain text.
    public static ChatTransportKind LastTransportOf(string peer) => Read(s => s.Last.TryGetValue(peer, out var k) ? k switch { "local" => ChatTransportKind.Local, "remote" => ChatTransportKind.Remote, "relay" => ChatTransportKind.Relay, _ => ChatTransportKind.None } : ChatTransportKind.None);

    public static void NoteTransport(string peer, ChatTransportKind kind)
    {
        var name = kind switch { ChatTransportKind.Local => "local", ChatTransportKind.Remote => "remote", ChatTransportKind.Relay => "relay", _ => "" };
        if (name.Length == 0) return;
        lock (gate)
        {
            var s = Current(out _);
            if (s.Last.TryGetValue(peer, out var old) && old == name) return;   // only a change is written
            s.Last[peer] = name;
            try { Save(s); } catch { }   // locked: nothing is written, the engine keeps it in memory
        }
    }

    // ---- who may even start a handshake from outside the private ranges ----
    static readonly object net = new();
    static readonly Dictionary<string, (long Start, int Count)> tries = new();
    static readonly Dictionary<string, (long Start, int Fails, long BannedUntil)> fails = new();

    public static string Key(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : ip.ToString();

    /// false when this address is blocked or has made more than 10 tries in the last minute
    public static bool SourceOk(IPAddress ip)
    {
        var key = Key(ip); var now = Environment.TickCount64;
        lock (net)
        {
            if (fails.TryGetValue(key, out var f) && f.BannedUntil > now) return false;
            if (tries.Count > 500) foreach (var k in tries.Where(x => now - x.Value.Start > 60_000).Select(x => x.Key).ToList()) tries.Remove(k);
            if (fails.Count > 500) foreach (var k in fails.Where(x => x.Value.BannedUntil <= now && now - x.Value.Start > 600_000).Select(x => x.Key).ToList()) fails.Remove(k);
            if (tries.Count > 2000) return false;
            var (start, count) = tries.TryGetValue(key, out var v) && now - v.Start <= 60_000 ? v : (now, 0);
            tries[key] = (start, count + 1);
            return count < 10;
        }
    }

    /// a handshake from this address failed (it spoke, but was not an allowed device or was not authentic): 5 times in 10 minutes blocks it for 15 minutes
    public static void Failed(IPAddress ip)
    {
        var key = Key(ip); var now = Environment.TickCount64;
        lock (net)
        {
            var has = fails.TryGetValue(key, out var f) && now - f.Start <= 600_000;
            var n = (has ? f.Fails : 0) + 1; var st = has ? f.Start : now;
            fails[key] = (st, n, n >= 5 ? now + 900_000 : 0);
        }
    }

    // ---- "Test address": only opens a connection and closes it again. Nothing is sent, so nothing is learned by anybody on the way. ----
    public static async Task<string> Test(string address)
    {
        var p = Parse(address ?? "");
        if (p == null) return "That is not a valid address. Use name.example.com:50621 or 203.0.113.5:50621.";
        IPAddress[] addrs;
        try
        {
            using var t = new CancellationTokenSource(6000);
            addrs = IPAddress.TryParse(p.Value.Host, out var lit) ? new[] { lit } : await Dns.GetHostAddressesAsync(p.Value.Host, t.Token);
        }
        catch { return "The name could not be found. Check the spelling and the internet connection of this device."; }
        if (addrs.Length == 0) return "The name could not be found. Check the spelling.";
        var refused = false;
        foreach (var ip in addrs.Take(4))
        {
            using var c = new TcpClient(ip.AddressFamily);
            try
            {
                using var t2 = new CancellationTokenSource(5000);
                await c.ConnectAsync(ip, p.Value.Port, t2.Token);
                return "Reached " + ip + " on port " + p.Value.Port + ". The address and the port-forward work. This only checks that something answers: the device itself is checked when chat connects.";
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { refused = true; }
            catch { }
        }
        return refused
            ? "The address was found but refused the connection. Is Move It chat open on that device, and is its remote access on?"
            : "No answer within 5 seconds. The router port-forward (to port " + p.Value.Port + ") or a firewall may be blocking it, the device may be off or offline, or the address may have changed.";
    }
}
