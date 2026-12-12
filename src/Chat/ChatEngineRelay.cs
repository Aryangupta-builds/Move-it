using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat, optional relay (Phase 9C). For devices that cannot reach each other directly (mobile data, carrier NAT, no port-forward). It needs a relay server that the PERSON runs
// (tools/relay/moveit-relay.js): Move It has no relay of its own, and nothing here works while remote access is off.
//
// How it works: both devices connect OUT to the relay over TLS. A device that others may call parks one waiting connection per allowed device ("listen"); a device that wants to talk
// connects with "dial" to the same room. The room is a hash of the two device IDs and a secret only those two know (ChatRelaySecret.cs). The relay then copies bytes between the two connections. On top of that pipe
// runs the SAME signed handshake and the SAME encrypted channel as everywhere else: the relay never has a key, cannot read, change or forge a message, and keeps nothing.
// What the relay can see is only metadata (the two IP addresses, the time, the amount of data). Until the two devices have exchanged the secret (one direct connection), the room comes from the IDs only: a stranger who knows them
// could block that room, but cannot pass the handshake.
// A relayed chat is treated as "remote" everywhere: it needs remote access ON and the device allowed, it counts towards the remote chat limit, and files need the remote files switch.
public static partial class ChatEngine
{
    // ---- Global servers: the admin and each member of a server in "global" mode reach each other through the relay named in the admin's SIGNED server state.
    // Only that pair and only through the relay (never a direct connection from the internet). The handshake and the encryption are the same as everywhere.
    /// peer -> relay address, for every intact Global server this device shares with that peer as admin and member
    static Dictionary<string, string> ServerLinks()
    {
        var links = new Dictionary<string, string>();
        try
        {
            var me = ChatId.DeviceId();
            foreach (var g in ChatGroups.All())
            {
                if (g.Server == null || g.Server.Mode != GroupRules.ModeGlobal || ChatRemote.ParseRelay(g.Server.Relay) == null) continue;
                if (!g.Members.Any(m => m.Id == me) || !ChatGroups.Intact(g)) continue;
                var hub = ChatHost.HubOf(g);
                if (hub == me || g.OwnerId == me) { foreach (var m in g.Members) if (m.Id != me) links.TryAdd(m.Id, g.Server.Relay); }
                if (hub != me) links.TryAdd(hub, g.Server.Relay);
                if (hub != me && g.OwnerId != me) links.TryAdd(g.OwnerId, g.Server.Relay);
            }
        }
        catch { }
        return links;
    }

    static string? ServerRelayFor(string peer) => ServerLinks().TryGetValue(peer, out var a) ? a : null;

    /// a server was changed, joined or deleted: waiting connections follow, and chats that are no longer allowed are closed
    public static void ServerLinksChanged() { RelayRefresh(); RemoteChanged(); }

    static string RelayRoom(string a, string b)
    {
        var (x, y) = string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
        var secret = ChatRelaySecret.For(a == ChatId.DeviceId() ? b : a);
        var text = secret.Length == 0 ? "moveit-relay-room-v1\n" + x + "\n" + y : "moveit-relay-room-v2\n" + x + "\n" + y + "\n" + secret;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    /// connects to the relay over TLS, sends the first line and waits for the answer (null when the relay closed). The caller owns the connection.
    static async Task<(TcpClient C, Stream S, string? Answer)> RelayOpen(string host, int port, string room, string role, int waitMs, CancellationToken ct)
    {
        var c = new TcpClient();
        try
        {
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct)) { t.CancelAfter(8000); await c.ConnectAsync(host, port, t.Token); }
            c.NoDelay = true; c.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            var ssl = new SslStream(c.GetStream(), false);   // the certificate and the host name are checked by Windows
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                t.CancelAfter(8000);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, t.Token);
            }
            await Write(ssl, new { t = "relay", v = 1, room, role }, ct);
            string? answer;
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct)) { t.CancelAfter(waitMs); answer = await Read(ssl, t.Token, 256); }
            string? word = null;
            if (answer != null) { try { using var d = JsonDocument.Parse(answer); word = d.RootElement.GetProperty("t").GetString(); } catch { } }
            return (c, ssl, word);
        }
        catch { c.Close(); throw; }
    }

    // ---- standby: one waiting connection on the relay for every device allowed for remote access ----
    static readonly object relayGate = new();
    static readonly Dictionary<string, (string Addr, CancellationTokenSource Cts)> standby = new();

    /// starts or stops the waiting connections to match the settings: needs the chat to be running, remote access ON and a relay address. Called when any of that changes.
    static void RelayRefresh()
    {
        lock (relayGate)
        {
            var want = new Dictionary<string, string>();
            if (listener != null && ChatRemote.Enabled)
            {
                var addr = ChatRemote.Relay;
                if (ChatRemote.ParseRelay(addr) != null) foreach (var p in ChatRemote.AllowedPeers().Take(8)) want[p] = addr;
            }
            if (listener != null) foreach (var (p, a) in ServerLinks().Take(ChatServerRelay.MaxMembersThroughRelay)) want[p] = a;   // the server's relay wins: both ends must use the same one
            foreach (var k in standby.Keys.ToList())
                if (!want.TryGetValue(k, out var a) || a != standby[k].Addr) { try { standby[k].Cts.Cancel(); } catch { } standby.Remove(k); }
            foreach (var (peer, addr) in want)
            {
                if (standby.ContainsKey(peer)) continue;
                var cts = new CancellationTokenSource(); standby[peer] = (addr, cts);
                var (host, port) = ChatRemote.ParseRelay(addr)!.Value;
                _ = Task.Run(() => RelayStandby(peer, host, port, cts.Token));
            }
        }
    }

    /// the network changed: a waiting connection may be dead without anybody noticing, so all of them are made again
    static void RelayRestart()
    {
        lock (relayGate) { foreach (var v in standby.Values) { try { v.Cts.Cancel(); } catch { } } standby.Clear(); }
        RelayRefresh();
    }

    static async Task RelayStandby(string peer, string host, int port, CancellationToken ct)
    {
        var backoff = 2000;
        while (!ct.IsCancellationRequested)
        {
            var t0 = Environment.TickCount64; TcpClient? c = null; var handed = false;
            try
            {
                var o = await RelayOpen(host, port, RelayRoom(ChatId.DeviceId(), peer), "listen", 630_000, ct);   // the relay lets a waiting device wait for 10 minutes, then it waits again
                c = o.C;
                if (o.Answer == "ok" && await remoteHandshakes.WaitAsync(5000, ct)) { handed = true; await Incoming(c, IPAddress.None, true, remoteHandshakes, ct, o.S, peer); }
            }
            catch { }
            finally { if (!handed) { try { c?.Close(); } catch { } } }
            if (ct.IsCancellationRequested) break;
            backoff = Environment.TickCount64 - t0 > 30_000 ? 2000 : Math.Min(backoff * 2, 60_000);   // a quick failure (relay down, a stranger in the room) waits longer each time
            try { await Task.Delay(backoff, ct); } catch { break; }
        }
    }

    /// "Test relay": connects over TLS and asks for a room nobody listens in. A working relay answers "none". Nothing about any device is sent.
    public static async Task<string> TestRelay(string address)
    {
        var p = ChatRemote.ParseRelay(address ?? "");
        if (p == null) return "That is not a valid address. Use relay.example.com:" + ChatRemote.DefaultRelayPort + ".";
        try
        {
            var o = await RelayOpen(p.Value.Host, p.Value.Port, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(), "dial", 14_000, CancellationToken.None);
            o.C.Close();
            return o.Answer == "none" ? "The relay answered correctly (secure connection ok). Both devices need the same relay address, remote access on, and each other allowed."
                : "Something answered, but it does not look like a Move It relay.";
        }
        catch (AuthenticationException) { return "The relay's certificate is not trusted, or does not match the name. Use a real certificate (for example from Let's Encrypt) and the name it was issued for."; }
        catch (SocketException) { return "The relay could not be reached. Check the address, that it is running and that its port is open."; }
        catch (OperationCanceledException) { return "The relay did not answer in time."; }
        catch { return "The relay could not be used."; }
    }
}
