using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat servers (Phase 8B). The JOIN CODE and how a device joins a Local server. Same rules, same bytes and same messages on Android (ChatServerJoin.kt).
//
// The code is one secret of 80 random bits, written as 16 characters (XXXX-XXXX-XXXX-XXXX, no 0 O 1 I). The secret never goes over the network:
//   - the room ID that finds the server is a hash of the secret
//   - the joiner and the host each send HMAC-SHA256(secret, fresh nonces), so each proves it knows the code without showing it
// A device that passes the code check does NOT get in. The host then opens a normal one-time pairing invitation for the server's group (ChatPairNet, version 2),
// so the existing rules stay as they are: the admin (or later a co-admin) approves, both screens show the same 6 digits, the new member gets keys only
// from its join on. A leaked code therefore opens the door a crack, never the room.
//
// Limits of this step (on purpose, see the design): Local only. The host listens only while joining is switched on (ChatServerJoin.Start), there is no
// failover and no relay yet (8C, 8D). A "use" is counted when a device passes the code check, whether the admin then accepts it or not.

public static class ChatJoinCode
{
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // 32 characters, 5 bits each
    public const int SecretBytes = 10;                                    // 80 bits = 16 characters

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(SecretBytes);

    public static string Format(byte[] secret)
    {
        var c = new char[16]; int acc = 0, bits = 0, o = 0;
        foreach (var b in secret)
        {
            acc = (acc << 8) | b; bits += 8;
            while (bits >= 5) { c[o++] = Alphabet[(acc >> (bits - 5)) & 31]; bits -= 5; }
            acc &= (1 << bits) - 1;
        }
        var s = new string(c);
        return s[..4] + "-" + s[4..8] + "-" + s[8..12] + "-" + s[12..16];
    }

    /// null when the text is not a code. Spaces and dashes are ignored, lower case is fine.
    public static byte[]? Parse(string? text)
    {
        if (text == null) return null;
        var sb = new StringBuilder();
        foreach (var ch in text) { if (ch is '-' or ' ' or '\t') continue; sb.Append(char.ToUpperInvariant(ch)); }
        if (sb.Length != 16) return null;
        var res = new byte[SecretBytes]; int acc = 0, bits = 0, o = 0;
        foreach (var ch in sb.ToString())
        {
            var v = Alphabet.IndexOf(ch);
            if (v < 0) return null;
            acc = (acc << 5) | v; bits += 5;
            if (bits >= 8) { res[o++] = (byte)((acc >> (bits - 8)) & 255); bits -= 8; acc &= (1 << bits) - 1; }
        }
        return res;
    }

    /// the ID of the server's meeting place on the network: a hash of the secret, so nobody on the way learns the code
    public static string Room(byte[] secret) => ChatId.B64(SHA256.HashData(Encoding.UTF8.GetBytes("moveit-server-room-v1\n" + ChatId.B64(secret))));

    static string Mac(byte[] secret, string label, string nonceJoiner, string nonceHost) =>
        ChatId.B64(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(label + "\n" + nonceJoiner + "\n" + nonceHost)));

    public static string HostProof(byte[] secret, string nonceJoiner, string nonceHost) => Mac(secret, "moveit-server-host-v1", nonceJoiner, nonceHost);
    public static string JoinProof(byte[] secret, string nonceJoiner, string nonceHost) => Mac(secret, "moveit-server-join-v1", nonceJoiner, nonceHost);
    public static bool Equal(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}

/// the join code of one server, kept on the admin's device (sealed, like the groups). Secret is the code as base64.
public sealed record ServerCode(string GroupId, string Secret, long CreatedAt, long ExpiresAt, int MaxUses, int Uses, int Generation, bool Locked);

public static class ServerCodes
{
    public const long HourMs = 3_600_000, DayMs = 86_400_000;
    public static readonly long[] LifeOptionsMs = { HourMs, DayMs, 7 * DayMs, 0 };   // 1 hour, 24 hours (default), 7 days, never (the screen warns)
    public const long DefaultLifeMs = DayMs;
    static readonly object gate = new();
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "servercodes.json");
    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static List<ServerCode> Load()
    {
        try
        {
            var json = ChatVault.ReadText(FilePath, "servercodes", "list", out _);
            return json == null ? new() : JsonSerializer.Deserialize<List<ServerCode>>(json, J) ?? new();
        }
        catch (ChatVaultLockedException) { throw new InvalidOperationException("The key store of this Windows account is locked, so the join code cannot be read or changed."); }
        catch
        {
            try { File.Move(FilePath, FilePath + ".bad", true); } catch { }   // kept, never used; the admin makes a new code
            return new();
        }
    }

    static void Store(List<ServerCode> list) => ChatVault.WriteText(FilePath, "servercodes", "list", JsonSerializer.Serialize(list, J));

    public static byte[] SecretOf(ServerCode c) => ChatId.Unb64(c.Secret);

    public static ServerCode? Get(string groupId) { try { lock (gate) return Load().FirstOrDefault(c => c.GroupId == groupId); } catch { return null; } }

    /// the code whose room is [room] (a joiner knows only the room)
    public static ServerCode? FindByRoom(string room)
    {
        try { lock (gate) return Load().FirstOrDefault(c => ChatJoinCode.Room(SecretOf(c)) == room); }
        catch { return null; }
    }

    static ServerCode Fresh(string groupId, long lifeMs, int maxUses, int generation) =>
        new(groupId, ChatId.B64(ChatJoinCode.NewSecret()), Now(), lifeMs <= 0 ? 0 : Now() + lifeMs, Math.Max(0, maxUses), 0, generation, false);

    static ServerCode Put(ServerCode c)
    {
        lock (gate)
        {
            var list = Load();
            list.RemoveAll(x => x.GroupId == c.GroupId);
            list.Add(c); Store(list);
            return c;
        }
    }

    static void NeedServerAdmin(string groupId)
    {
        var g = ChatGroups.Get(groupId);
        if (g == null || g.Server == null || !ChatGroups.OwnsIntact(groupId)) throw new InvalidOperationException("Only the admin of an intact server can manage its join code.");
    }

    /// makes the first code of a server, or replaces it (same as Reset)
    public static ServerCode Create(string groupId, long lifeMs = DefaultLifeMs, int maxUses = 0)
    {
        NeedServerAdmin(groupId);
        var old = Get(groupId);
        return Put(Fresh(groupId, lifeMs, maxUses, (old?.Generation ?? 0) + 1));
    }

    /// a new secret: the old code stops working at once, a request that is waiting is cancelled, devices that are already members are not affected
    public static ServerCode Reset(string groupId)
    {
        NeedServerAdmin(groupId);
        var old = Get(groupId);
        long life = old == null || old.ExpiresAt == 0 ? (old == null ? DefaultLifeMs : 0) : Math.Max(HourMs, old.ExpiresAt - old.CreatedAt);
        var c = Put(Fresh(groupId, life, old?.MaxUses ?? 0, (old?.Generation ?? 0) + 1));
        ChatPairNet.Stop();
        return c;
    }

    /// new expiry (counted from now) and use limit for the same code
    public static ServerCode Configure(string groupId, long lifeMs, int maxUses)
    {
        NeedServerAdmin(groupId);
        var old = Get(groupId) ?? throw new InvalidOperationException("Make a join code first.");
        return Put(old with { ExpiresAt = lifeMs <= 0 ? 0 : Now() + lifeMs, MaxUses = Math.Max(0, maxUses), Locked = false });
    }

    /// after too many wrong tries the code is switched off until the admin starts it again (the same code, counters at zero)
    public static void Lock(string groupId) { try { var c = Get(groupId); if (c != null && !c.Locked) Put(c with { Locked = true }); } catch { } }
    public static ServerCode Resume(string groupId) { NeedServerAdmin(groupId); var c = Get(groupId) ?? throw new InvalidOperationException("Make a join code first."); JoinGuard.ForgetServer(groupId); return Put(c with { Locked = false }); }

    public static void Remove(string groupId) { lock (gate) { var list = Load(); if (list.RemoveAll(x => x.GroupId == groupId) > 0) Store(list); } }

    /// null reason = the code can be used now
    public static bool Usable(ServerCode c, out string reason)
    {
        reason = "";
        if (c.Locked) reason = "locked";
        else if (c.ExpiresAt != 0 && Now() >= c.ExpiresAt) reason = "expired";
        else if (c.MaxUses > 0 && c.Uses >= c.MaxUses) reason = "used";
        return reason.Length == 0;
    }

    /// counts one use if the code is still usable (the check and the count happen together)
    public static bool TryUse(string groupId)
    {
        lock (gate)
        {
            var list = Load();
            var i = list.FindIndex(c => c.GroupId == groupId);
            if (i < 0 || !Usable(list[i], out _)) return false;
            list[i] = list[i] with { Uses = list[i].Uses + 1 };
            Store(list);
            return true;
        }
    }

    /// the text of the QR and the link to share: moveit://server#1.<code>|<relay>|<addresses of this device>
    public static string Link(ServerCode c, string relay) => "moveit://server#1." + ChatJoinCode.Format(SecretOf(c)) + "|" + relay + "|" + string.Join(",", ChatPairNet.LanIps());
}

/// wrong tries, counted in memory. One address: 5 wrong within 10 minutes = 15 minutes without an answer. One server: 30 wrong within an hour (from any address,
/// the relay will show one address for everybody) = the code is switched off until the admin starts it again.
public static class JoinGuard
{
    const int AddrFails = 5, ServerFails = 30;
    const long AddrWindowMs = 10 * 60_000, AddrBlockMs = 15 * 60_000, ServerWindowMs = 60 * 60_000;
    static readonly object gate = new();
    static readonly Dictionary<string, (long Start, int Fails, long BlockedUntil)> addr = new();
    static readonly Dictionary<string, (long Start, int Fails)> server = new();

    public static bool AddressBlocked(IPAddress ip)
    {
        lock (gate) return addr.TryGetValue(ChatRemote.Key(ip), out var f) && f.BlockedUntil > Environment.TickCount64;
    }

    public static void WrongFromAddress(IPAddress ip)
    {
        var key = ChatRemote.Key(ip); var now = Environment.TickCount64;
        lock (gate)
        {
            if (addr.Count > 500) foreach (var k in addr.Where(x => x.Value.BlockedUntil <= now && now - x.Value.Start > AddrWindowMs).Select(x => x.Key).ToList()) addr.Remove(k);
            var has = addr.TryGetValue(key, out var f) && now - f.Start <= AddrWindowMs;
            var n = (has ? f.Fails : 0) + 1; var st = has ? f.Start : now;
            addr[key] = (st, n, n >= AddrFails ? now + AddrBlockMs : 0);
        }
    }

    /// true when this wrong try was the one that switches the code off
    public static bool WrongForServer(string groupId)
    {
        var now = Environment.TickCount64;
        lock (gate)
        {
            var has = server.TryGetValue(groupId, out var f) && now - f.Start <= ServerWindowMs;
            var n = (has ? f.Fails : 0) + 1;
            server[groupId] = (has ? f.Start : now, n);
            return n >= ServerFails;
        }
    }

    public static void RightFromAddress(IPAddress ip) { lock (gate) addr.Remove(ChatRemote.Key(ip)); }
    public static void ForgetServer(string groupId) { lock (gate) server.Remove(groupId); }
}

public static class ChatServerJoin
{
    public const int Port = 50622;   // TCP for the join, UDP for "is anybody here with this code?"
    const string Hello = "moveit-server-join-v1", Probe = "moveit-server-probe-v1", Here = "moveit-server-here-v1";
    static readonly object gate = new();
    static TcpListener? tcp;
    static UdpClient? udp;
    static CancellationTokenSource? cts;

    public static bool Running { get { lock (gate) return tcp != null; } }

    // ================= host side (the admin's device) =================

    /// starts answering joins for every server this device is the admin of. [ask], [approved] and [incomplete] are the callbacks of ChatPairNet.Host (the admin sees the
    /// request with its 6 digits and decides). Throws when the port is taken. Joining stays on until Stop or the end of the app (8C will start it with the host service).
    public static void Start(string myName, Func<ChatPairing.Pending, Task<bool>> ask, Action<ChatDevice> approved, Action? incomplete = null)
    {
        lock (gate)
        {
            if (tcp != null) return;
            var l = new TcpListener(IPAddress.Any, Port);
            try { l.Start(); } catch (SocketException) { throw new InvalidOperationException("Port " + Port + " is used by another program, so joining cannot be switched on."); }
            var c = new CancellationTokenSource();
            tcp = l; cts = c;
            try { udp = new UdpClient(new IPEndPoint(IPAddress.Any, Port)); } catch { udp = null; }   // without it only the QR or the link finds this device, not the typed code
            _ = Task.Run(() => ServeTcp(l, c.Token, myName, ask, approved, incomplete));
            if (udp != null) { var u = udp; _ = Task.Run(() => ServeUdp(u, c.Token)); }
        }
    }

    public static void Stop()
    {
        lock (gate)
        {
            try { cts?.Cancel(); } catch { }
            try { tcp?.Stop(); } catch { }
            try { udp?.Close(); } catch { }
            tcp = null; udp = null; cts = null;
        }
    }

    static async Task ServeTcp(TcpListener l, CancellationToken ct, string myName, Func<ChatPairing.Pending, Task<bool>> ask, Action<ChatDevice> approved, Action? incomplete)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(ct); } catch { break; }
                _ = Task.Run(() => Handle(c, myName, ask, approved, incomplete, ct));
            }
        }
        catch { }
    }

    static Task Reply(NetworkStream ns, object o, CancellationToken ct) => ChatPairNet.WriteLine(ns, o, ct);

    static async Task Handle(TcpClient c, string myName, Func<ChatPairing.Pending, Task<bool>> ask, Action<ChatDevice> approved, Action? incomplete, CancellationToken ct)
    {
        var ip = (c.Client.RemoteEndPoint as IPEndPoint)?.Address;
        if (ip == null || !ChatPairNet.IsPrivate(ip) || JoinGuard.AddressBlocked(ip) || !ChatGuard.Enter(ip)) { c.Dispose(); return; }
        bool good = false;
        try
        {
            using var _c = c;
            var ns = c.GetStream();
            using var rd = CancellationTokenSource.CreateLinkedTokenSource(ct); rd.CancelAfter(15_000);
            string room, nj;
            using (var hello = JsonDocument.Parse(await ChatPairNet.ReadLine(ns, rd.Token)))
            {
                var r = hello.RootElement;
                if (r.GetProperty("hello").GetString() != Hello) return;
                room = r.GetProperty("room").GetString() ?? ""; nj = r.GetProperty("nonce").GetString() ?? "";
                if (room.Length is 0 or > 64 || nj.Length is 0 or > 64) return;
            }
            var rec = ServerCodes.FindByRoom(room);
            if (rec == null) { JoinGuard.WrongFromAddress(ip); return; }   // no such code here: no answer at all
            if (!ServerCodes.Usable(rec, out var why)) { await Reply(ns, new { ok = false, reason = why }, rd.Token); return; }
            var secret = ServerCodes.SecretOf(rec);
            var nh = ChatId.B64(RandomNumberGenerator.GetBytes(16));
            await Reply(ns, new { nonce = nh, hp = ChatJoinCode.HostProof(secret, nj, nh) }, rd.Token);   // the host proves it knows the code first
            string jp;
            using (var d2 = JsonDocument.Parse(await ChatPairNet.ReadLine(ns, rd.Token))) jp = d2.RootElement.GetProperty("jp").GetString() ?? "";
            if (!ChatJoinCode.Equal(jp, ChatJoinCode.JoinProof(secret, nj, nh)))
            {
                JoinGuard.WrongFromAddress(ip);
                if (JoinGuard.WrongForServer(rec.GroupId)) ServerCodes.Lock(rec.GroupId);
                await Reply(ns, new { ok = false, reason = "wrong" }, rd.Token);
                return;
            }
            if (!ChatGroups.CanInviteTo(rec.GroupId)) { await Reply(ns, new { ok = false, reason = "closed" }, rd.Token); return; }
            if (ChatPairNet.Hosting) { await Reply(ns, new { ok = false, reason = "busy" }, rd.Token); return; }
            if (!ServerCodes.TryUse(rec.GroupId)) { await Reply(ns, new { ok = false, reason = "used" }, rd.Token); return; }
            var link = ChatPairNet.Host(myName, ask, approved, incomplete, rec.GroupId);   // the normal one-time invitation of this server's group: the admin still has to approve
            if (link == null) { await Reply(ns, new { ok = false, reason = "network" }, rd.Token); return; }
            good = true;
            await Reply(ns, new { ok = true, invite = link }, rd.Token);
        }
        catch { }
        finally { ChatGuard.Leave(ip); if (good) JoinGuard.RightFromAddress(ip); }
    }

    static async Task ServeUdp(UdpClient u, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var res = await u.ReceiveAsync(ct);
                if (res.Buffer.Length > 200 || !ChatPairNet.IsPrivate(res.RemoteEndPoint.Address) || JoinGuard.AddressBlocked(res.RemoteEndPoint.Address)) continue;
                var p = Encoding.UTF8.GetString(res.Buffer).Split(' ');
                if (p.Length != 2 || p[0] != Probe) continue;
                var rec = ServerCodes.FindByRoom(p[1]);
                if (rec == null || !ServerCodes.Usable(rec, out _)) continue;   // silent: the answer only goes to somebody who knows the code
                await u.SendAsync(Encoding.UTF8.GetBytes(Here + " " + p[1]), res.RemoteEndPoint, ct);
            }
        }
        catch { }
    }

    // ================= joining side =================

    /// a typed code (no address) or the text of a QR / link. Only private addresses are kept.
    public static (byte[] Secret, string Relay, List<string> Ips)? ParseInput(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        const string prefix = "moveit://server#1.";
        if (!t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var s = ChatJoinCode.Parse(t);
            return s == null ? null : (s, "", new List<string>());
        }
        var parts = t[prefix.Length..].Split('|');
        if (parts.Length != 3) return null;
        var sec = ChatJoinCode.Parse(parts[0]);
        var relay = parts[1].Trim();
        if (sec == null || relay.Length > GroupRules.MaxRelayLength) return null;
        var ips = parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => IPAddress.TryParse(x, out var ip) && ChatPairNet.IsPrivate(ip)).Take(4).ToList();
        return (sec, relay, ips);
    }

    static List<IPAddress> Broadcasts()
    {
        var list = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var u in ni.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || !ChatPairNet.IsPrivate(u.Address) || u.IPv4Mask == null) continue;
                    var a = u.Address.GetAddressBytes(); var m = u.IPv4Mask.GetAddressBytes();
                    var b = new byte[4]; for (int i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
                    var bc = new IPAddress(b);
                    if (!list.Contains(bc)) list.Add(bc);
                }
            }
        }
        catch { }
        return list.Take(6).ToList();
    }

    /// typed code only: asks the local network "is a server with this room here?" and returns the addresses that answered (about 2.5 seconds)
    static async Task<List<string>> ProbeLan(string room, CancellationToken ct)
    {
        var found = new List<string>();
        try
        {
            using var u = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            var msg = Encoding.UTF8.GetBytes(Probe + " " + room);
            var targets = Broadcasts();
            _ = Task.Run(async () =>
            {
                try { for (int i = 0; i < 3; i++) { foreach (var t in targets) { try { await u.SendAsync(msg, new IPEndPoint(t, Port), ct); } catch { } } await Task.Delay(400, ct); } } catch { }
            });
            var until = Environment.TickCount64 + 2500;
            while (Environment.TickCount64 < until)
            {
                using var rc = CancellationTokenSource.CreateLinkedTokenSource(ct); rc.CancelAfter(500);
                try
                {
                    var r = await u.ReceiveAsync(rc.Token);
                    var ip = r.RemoteEndPoint.Address;
                    if (ChatPairNet.IsPrivate(ip) && Encoding.UTF8.GetString(r.Buffer) == Here + " " + room && !found.Contains(ip.ToString())) found.Add(ip.ToString());
                }
                catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return found;
    }

    static string Why(string? reason) => reason switch
    {
        "expired" => "This join code has expired. Ask the admin for a new one.",
        "locked" => "This join code was switched off after too many wrong tries. Ask the admin to start it again.",
        "used" => "This join code has reached its limit. Ask the admin for a new one.",
        "wrong" => "That is not the right join code.",
        "closed" => "This server cannot take another device right now.",
        "busy" => "The admin is looking at another request. Try again in a minute.",
        "network" => "The admin's device has no usable network.",
        _ => "The server did not accept the join."
    };

    /// [input] is a typed code or the text of a QR / link. [code] gets the 6 digits to compare, [commit] stores the admin as a paired device, [group] gets the server (null if it did not arrive).
    /// Throws with a readable message. The same callbacks as ChatPairNet.Join, which this finishes with.
    public static async Task<ChatDevice> Join(string input, string myName, Action<string> code, Action<ChatDevice> commit, CancellationToken ct, Action<ChatGroup?>? group = null)
    {
        var parsed = ParseInput(input) ?? throw new InvalidOperationException("This is not a Move It server code. It looks like XXXX-XXXX-XXXX-XXXX.");
        var (secret, relay, ips) = parsed;
        var room = ChatJoinCode.Room(secret);
        if (ips.Count == 0) ips = await ProbeLan(room, ct);
        if (ips.Count == 0)
            throw new InvalidOperationException(relay.Length > 0
                ? "This server is reached over the internet, which comes in a later update. Join from the same network, or scan the QR code there."
                : "No server with this code was found on this network. Check the code, use the same Wi-Fi as the admin, or scan the QR code.");

        TcpClient? found = null;
        foreach (var s in ips.Take(4))
        {
            if (!IPAddress.TryParse(s, out var ip) || !ChatPairNet.IsPrivate(ip)) continue;   // never the internet
            var c = new TcpClient(ip.AddressFamily);
            try { using var t = CancellationTokenSource.CreateLinkedTokenSource(ct); t.CancelAfter(3000); await c.ConnectAsync(ip, Port, t.Token); found = c; break; }
            catch { c.Dispose(); }
        }
        if (found == null) throw new InvalidOperationException("Could not reach the server. Use the same Wi-Fi as the admin, and check that joining is switched on there.");

        string invite;
        using (found)
        {
            try
            {
                var ns = found.GetStream();
                using var rd = CancellationTokenSource.CreateLinkedTokenSource(ct); rd.CancelAfter(20_000);
                var nj = ChatId.B64(RandomNumberGenerator.GetBytes(16));
                await ChatPairNet.WriteLine(ns, new { hello = Hello, room, nonce = nj }, rd.Token);
                using (var doc = JsonDocument.Parse(await ChatPairNet.ReadLine(ns, rd.Token)))
                {
                    var r = doc.RootElement;
                    if (r.TryGetProperty("ok", out var okp) && okp.ValueKind == JsonValueKind.False) throw new InvalidOperationException(Why(r.TryGetProperty("reason", out var rp) ? rp.GetString() : null));
                    var nh = r.GetProperty("nonce").GetString() ?? "";
                    if (nh.Length is 0 or > 64 || !ChatJoinCode.Equal(r.GetProperty("hp").GetString() ?? "", ChatJoinCode.HostProof(secret, nj, nh)))
                        throw new InvalidOperationException("The device that answered does not know this join code, so it was not trusted.");
                    await ChatPairNet.WriteLine(ns, new { jp = ChatJoinCode.JoinProof(secret, nj, nh) }, rd.Token);
                }
                using var res = JsonDocument.Parse(await ChatPairNet.ReadLine(ns, rd.Token));
                var a = res.RootElement;
                if (!a.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True) throw new InvalidOperationException(Why(a.TryGetProperty("reason", out var rp2) ? rp2.GetString() : null));
                invite = a.GetProperty("invite").GetString() ?? "";
            }
            catch (InvalidOperationException) { throw; }
            catch (OperationCanceledException) { throw new InvalidOperationException("The server did not answer in time."); }
            catch { throw new InvalidOperationException("The server sent an unexpected answer."); }
        }
        if (invite.Length is 0 or > 1000 || !invite.StartsWith("moveit://pair#2.")) throw new InvalidOperationException("The server sent an invitation that is not supported.");
        // the rest is the normal pairing: the admin approves, both screens show the same 6 digits, the signed group state arrives and is checked
        return await ChatPairNet.Join(invite, myName, code, commit, ct, group);
    }
}
