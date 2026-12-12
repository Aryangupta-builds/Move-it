using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat, pairing over the local network: one JSON line each way. It carries public keys, names and signatures only.
// Only private addresses are accepted or contacted (Wi-Fi, Ethernet, USB tethering). Never the internet.
// Three lines in the normal direction: request (joiner), answer (owner, signed), ack (joiner). The owner trusts the joiner only after the ack,
// and the joiner sends the ack only after it checked the answer and stored the owner, so a pairing that breaks half way never leaves one side
// trusting a device that did not finish.
public static class ChatPairNet
{
    static readonly object gate = new();
    static TcpListener? listener;
    static CancellationTokenSource? cts;

    public static bool IsPrivate(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        var b = a.GetAddressBytes();
        if (b.Length == 4) return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        return a.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
    }

    internal static List<string> LanIps()
    {
        var list = new List<string>();
        try { var best = Net.LocalIp(); if (IPAddress.TryParse(best, out var ip) && !IPAddress.IsLoopback(ip) && IsPrivate(ip)) list.Add(best); } catch { }
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var u in ni.GetIPProperties().UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(u.Address) && !list.Contains(u.Address.ToString())) list.Add(u.Address.ToString());
            }
        }
        catch { }
        return list.Take(4).ToList();
    }

    internal static async Task<string> ReadLine(Stream s, CancellationToken ct, int max = 4096)
    {
        var ms = new MemoryStream(); var one = new byte[1];
        while (ms.Length < max)
        {
            if (await s.ReadAsync(one.AsMemory(0, 1), ct) == 0 || one[0] == (byte)'\n') break;
            ms.WriteByte(one[0]);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    internal static Task WriteLine(Stream s, object o, CancellationToken ct) =>
        s.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o) + "\n"), ct).AsTask();

    /// Returns the link for the QR (null: no usable network). [ask] shows the owner the request and answers yes or no. [approved] runs after the answer was delivered.
    public static string? Host(string myName, Func<ChatPairing.Pending, Task<bool>> ask, Action<ChatDevice> approved, Action? incomplete = null, string? groupId = null)
    {
        lock (gate)
        {
            StopLocked();
            var ips = LanIps();
            if (ips.Count == 0) return null;
            var l = new TcpListener(IPAddress.Any, 0); l.Start();
            var c = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            listener = l; cts = c;
            var link = ChatPairing.Invite(groupId) + "|" + string.Join(",", ips) + "|" + ((IPEndPoint)l.LocalEndpoint).Port;
            _ = Task.Run(() => Serve(l, c.Token, myName, ask, approved, incomplete));
            return link;
        }
    }

    public static void Stop() { lock (gate) StopLocked(); }

    /// a pairing invitation is open right now (Phase 8B: a server join waits until it is over)
    public static bool Hosting { get { lock (gate) return listener != null; } }

    static void StopLocked()
    {
        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        cts = null; listener = null;
        ChatPairing.RevokeInvites();
    }

    static async Task Serve(TcpListener l, CancellationToken ct, string myName, Func<ChatPairing.Pending, Task<bool>> ask, Action<ChatDevice> approved, Action? incomplete)
    {
        int bad = 0;
        try
        {
            while (!ct.IsCancellationRequested && bad < 10)   // ten bad tries close the invitation (abuse protection)
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(ct); } catch { break; }
                using (c)
                {
                    if (c.Client.RemoteEndPoint is not IPEndPoint ep || !IsPrivate(ep.Address)) { bad++; continue; }
                    if (await Handle(c, myName, ask, approved, incomplete, ct)) break;   // the invitation is used up
                    bad++;
                }
            }
        }
        catch { }
        finally { lock (gate) { if (listener == l) StopLocked(); else try { l.Stop(); } catch { } } }
    }

    /// true when a valid request used the invitation (approved or not)
    static async Task<bool> Handle(TcpClient c, string myName, Func<ChatPairing.Pending, Task<bool>> ask, Action<ChatDevice> approved, Action? incomplete, CancellationToken ct)
    {
        bool used = false;
        try
        {
            var ns = c.GetStream();
            ChatPairing.Request req;
            using (var rd = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                rd.CancelAfter(10_000);
                using var doc = JsonDocument.Parse(await ReadLine(ns, rd.Token));
                var r = doc.RootElement;
                req = new ChatPairing.Request(r.GetProperty("key").GetString()!, r.GetProperty("name").GetString()!, r.GetProperty("platform").GetString()!,
                    r.GetProperty("challenge").GetString()!, r.GetProperty("sig").GetString()!,
                    r.TryGetProperty("group", out var gp) && gp.ValueKind == JsonValueKind.String ? gp.GetString()! : "");
            }
            var p = ChatPairing.Receive(req);
            if (p == null) return false;
            used = true;
            // a group invitation is only answered while this laptop still owns an intact group that may take one more device
            var gid = req.GroupId;
            var t = gid.Length == 0 || ChatGroups.CanInviteTo(gid) ? ask(p) : Task.FromResult(false);
            bool ok = await Task.WhenAny(t, Task.Delay(60_000, ct)) == t && await t;
            object answer = ok
                ? new { ok = true, key = ChatId.B64(ChatId.PublicKey()), name = myName, platform = "windows",
                        sig = ChatId.B64(ChatId.Sign(gid.Length == 0 ? ChatPairing.ReplyBytes(p.DeviceId, req.Challenge, myName, "windows") : ChatPairing.ReplyBytesV3(p.DeviceId, req.Challenge, myName, "windows", gid))) }
                : new { ok = false };
            await WriteLine(ns, answer, ct);
            if (ok)
            {
                // the joiner confirms (ack) only after it stored this device; without it nothing is added here
                bool confirmed = false;
                try
                {
                    using var ackCt = CancellationTokenSource.CreateLinkedTokenSource(ct); ackCt.CancelAfter(10_000);
                    using var ack = JsonDocument.Parse(await ReadLine(ns, ackCt.Token));
                    confirmed = ack.RootElement.TryGetProperty("ack", out var a) && a.ValueKind == JsonValueKind.True;
                }
                catch { }
                if (confirmed)
                {
                    var dev = new ChatDevice(p.DeviceId, req.Name, "device", req.Platform, req.PublicKey, true, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    // the device joins the group HERE, before the screen is told, so the screen always shows the finished state
                    string? payload = gid.Length > 0 ? GroupPayload(gid, dev) : null;
                    try { ChatPeers.Note(p.DeviceId, ((IPEndPoint)c.Client.RemoteEndPoint!).Address); } catch { }   // where to reach it for chat
                    approved(dev);
                    if (payload != null) { try { await ns.WriteAsync(Encoding.UTF8.GetBytes(payload + "\n"), ct); } catch { } }
                }
                else try { incomplete?.Invoke(); } catch { }
            }
        }
        catch { }
        return used;
    }

    // the owner adds the new device to the group (a device that is already a member just gets the current state) and returns the signed state as one JSON line
    static string GroupPayload(string gid, ChatDevice dev)
    {
        try
        {
            var g = ChatGroups.Get(gid);
            if (g != null && !g.Members.Any(m => m.Id == dev.Id)) g = ChatGroups.AddMember(gid, dev);
            return g == null ? "{\"group\":null}" : "{\"group\":" + ChatGroups.ToJson(g) + "}";
        }
        catch { return "{\"group\":null}"; }
    }

    /// [code] gets the 6 digits to compare while the other device decides. [commit] stores the owner on this laptop: it runs after the answer was
    /// checked and BEFORE the ack is sent. Throws with a readable message.
    public static async Task<ChatDevice> Join(string link, string myName, Action<string> code, Action<ChatDevice> commit, CancellationToken ct, Action<ChatGroup?>? group = null)
    {
        var parts = link.Trim().Split('|');
        if (parts.Length != 3) throw new InvalidOperationException("This is not a Move It chat invitation.");
        var j = ChatPairing.Join(parts[0], myName) ?? throw new InvalidOperationException("This invitation is not supported.");
        var (hostId, req) = j;
        if (!int.TryParse(parts[2], out var port) || port < 1 || port > 65535) throw new InvalidOperationException("This is not a Move It chat invitation.");
        TcpClient? found = null;
        foreach (var s in parts[1].Split(',').Take(4))
        {
            if (!IPAddress.TryParse(s, out var ip) || !IsPrivate(ip)) continue;   // an invitation can never point this laptop at the internet
            var c = new TcpClient(ip.AddressFamily);
            try { using var t = CancellationTokenSource.CreateLinkedTokenSource(ct); t.CancelAfter(3000); await c.ConnectAsync(ip, port, t.Token); found = c; break; }
            catch { c.Dispose(); }
        }
        if (found == null) throw new InvalidOperationException("Could not reach the other device. Use the same Wi-Fi, a cable or USB tethering.");
        using (found)
        {
            try
            {
                var ns = found.GetStream();
                code(ChatPairing.CheckCode(hostId, ChatId.DeviceId(), req.Challenge));
                await WriteLine(ns, new { key = req.PublicKey, name = req.Name, platform = req.Platform, challenge = req.Challenge, sig = req.Signature, group = req.GroupId }, ct);
                using var rd = CancellationTokenSource.CreateLinkedTokenSource(ct); rd.CancelAfter(70_000);
                using var doc = JsonDocument.Parse(await ReadLine(ns, rd.Token));
                var r = doc.RootElement;
                if (!r.GetProperty("ok").GetBoolean()) throw new InvalidOperationException("The other device did not approve.");
                var keyText = r.GetProperty("key").GetString()!; var name = r.GetProperty("name").GetString()!; var platform = r.GetProperty("platform").GetString()!;
                var key = ChatId.Unb64(keyText);
                if (platform is not ("android" or "windows") || ChatId.IdOf(key) != hostId ||
                    !ChatId.Verify(key, req.GroupId.Length == 0 ? ChatPairing.ReplyBytes(ChatId.DeviceId(), req.Challenge, name, platform) : ChatPairing.ReplyBytesV3(ChatId.DeviceId(), req.Challenge, name, platform, req.GroupId), ChatId.Unb64(r.GetProperty("sig").GetString()!)))
                    throw new InvalidOperationException("The answer did not come from the invited device.");
                var dev = new ChatDevice(hostId, ChatPairing.Clean(name), "device", platform, keyText, true, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                commit(dev);                                           // stored here first ...
                try { ChatPeers.Note(hostId, ((IPEndPoint)found.Client.RemoteEndPoint!).Address); } catch { }   // where to reach it for chat
                await WriteLine(ns, new { ack = true }, ct);           // ... then the owner is told it may trust this device
                if (req.GroupId.Length > 0)
                {
                    // the owner now sends the signed state of the group. It is kept only if the owner's signature and the whole group check out.
                    ChatGroup? got = null;
                    try
                    {
                        using var gt = CancellationTokenSource.CreateLinkedTokenSource(ct); gt.CancelAfter(15_000);
                        using var gd = JsonDocument.Parse(await ReadLine(ns, gt.Token, 32768));
                        if (gd.RootElement.TryGetProperty("group", out var ge) && ge.ValueKind == JsonValueKind.Object)
                        {
                            var parsed = ChatGroups.FromJson(ge.GetRawText());
                            if (parsed != null && parsed.Id == req.GroupId && parsed.OwnerId == hostId) got = ChatGroups.Accept(parsed);
                        }
                    }
                    catch { }
                    try { group?.Invoke(got); } catch { }
                }
                return dev;
            }
            catch (InvalidOperationException) { throw; }
            catch (OperationCanceledException) { throw new InvalidOperationException("The other device did not answer in time."); }
            catch { throw new InvalidOperationException("The other device sent an unexpected answer."); }
        }
    }
}
