using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat, group update (Phase 2). The owner of a group signs a new state every time something changes (a device is removed, a permission changes, the key
// version goes up). A group update carries that signed state to another device of the group, without a permanent connection (that comes with the chat engine):
//   owner: "Send the group update" shows a QR / code. It works for 5 minutes and for any number of devices of that group.
//   other device: scans or pastes it. It proves who it is (signs a fresh challenge) and gets the CURRENT signed state, only if the group knows it:
//   as a member, or as a device that was removed (so it learns about the removal and drops its copy).
// Nobody has to trust the connection: the state is checked with the owner's signature (ChatGroups.Apply) and an older state changes nothing.
// A device that never gets the update keeps its old copy until it does: removal is final for the owner at once, for the removed device after it sees the update.
public static class ChatGroupSync
{
    static readonly object gate = new();
    static TcpListener? listener;
    static CancellationTokenSource? cts;

    static byte[] ReqBytes(string ownerId, string challenge, string groupId, string nonce) =>
        Encoding.UTF8.GetBytes(string.Join("\n", "moveit-sync-req-v1", ownerId, challenge, groupId, nonce));

    /// Returns the code for the QR (null: no usable network). Throws when this laptop does not own an intact group with that ID.
    /// [served] gets the ID of every device that received the state (called from a background thread).
    public static string? Host(string groupId, Action<string>? served = null)
    {
        lock (gate)
        {
            StopLocked();
            if (!ChatGroups.OwnsIntact(groupId)) throw new InvalidOperationException("Only the owner of an intact group can send its update.");
            var ips = ChatPairNet.LanIps();
            if (ips.Count == 0) return null;
            var challenge = ChatId.B64(RandomNumberGenerator.GetBytes(24));
            var l = new TcpListener(IPAddress.Any, 0); l.Start();
            var c = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            listener = l; cts = c;
            _ = Task.Run(() => Serve(l, c.Token, groupId, challenge, served));
            return "moveit://sync#1." + ChatId.DeviceId() + "." + challenge + "." + groupId + "|" + string.Join(",", ips) + "|" + ((IPEndPoint)l.LocalEndpoint).Port;
        }
    }

    public static void Stop() { lock (gate) StopLocked(); }

    static void StopLocked()
    {
        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        cts = null; listener = null;
    }

    static async Task Serve(TcpListener l, CancellationToken ct, string groupId, string challenge, Action<string>? served)
    {
        int bad = 0, total = 0;
        var nonces = new HashSet<string>();
        try
        {
            while (!ct.IsCancellationRequested && bad < 10 && total < 100)   // ten bad tries or 100 connections close it (abuse protection)
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(ct); } catch { break; }
                total++;
                using (c)
                {
                    if (c.Client.RemoteEndPoint is not IPEndPoint ep || !ChatPairNet.IsPrivate(ep.Address)) { bad++; continue; }
                    var who = await Handle(c, groupId, challenge, nonces, ct);
                    if (who == null) bad++;
                    else { try { served?.Invoke(who); } catch { } }
                }
            }
        }
        catch { }
        finally { lock (gate) { if (listener == l) StopLocked(); else try { l.Stop(); } catch { } } }
    }

    // the ID of the device that got the state, or null
    static async Task<string?> Handle(TcpClient c, string groupId, string challenge, HashSet<string> nonces, CancellationToken ct)
    {
        try
        {
            var ns = c.GetStream();
            using var rd = CancellationTokenSource.CreateLinkedTokenSource(ct); rd.CancelAfter(10_000);
            using var doc = JsonDocument.Parse(await ChatPairNet.ReadLine(ns, rd.Token));
            var r = doc.RootElement;
            var keyText = r.GetProperty("key").GetString(); var nonce = r.GetProperty("nonce").GetString(); var sig = r.GetProperty("sig").GetString();
            if (string.IsNullOrEmpty(keyText) || string.IsNullOrEmpty(nonce) || nonce.Length > 64 || string.IsNullOrEmpty(sig) || !nonces.Add(nonce)) return null;   // a repeated nonce is a replay
            var key = ChatId.Unb64(keyText);
            var me = ChatId.DeviceId();
            if (!ChatId.Verify(key, ReqBytes(me, challenge, groupId, nonce), ChatId.Unb64(sig))) return null;
            var id = ChatId.IdOf(key);
            var g = ChatGroups.Get(groupId);   // read fresh: the owner may have changed the group while the code was open
            if (g == null || g.OwnerId != me || !ChatGroups.Intact(g) || !(g.Members.Any(m => m.Id == id) || g.Revoked.Contains(id)))
            {
                await ChatPairNet.WriteLine(ns, new { group = (object?)null }, rd.Token);   // strangers learn nothing about the group
                return null;
            }
            await ns.WriteAsync(Encoding.UTF8.GetBytes("{\"group\":" + ChatGroups.ToJson(g) + "}\n"), rd.Token);
            return id;
        }
        catch { return null; }
    }

    /// other device: [link] is the owner's code. Returns what happened and the group's name. Throws with a readable message.
    public static async Task<(GroupUpdate Result, string Name)> Fetch(string link, CancellationToken ct)
    {
        var parts = link.Trim().Split('|');
        const string prefix = "moveit://sync#";
        var head = parts.Length == 3 && parts[0].StartsWith(prefix) ? parts[0][prefix.Length..].Split('.') : Array.Empty<string>();
        if (head.Length != 4 || head[0] != "1" || !int.TryParse(parts[2], out var port) || port < 1 || port > 65535 || head[3].Length is 0 or > 64)
            throw new InvalidOperationException("This is not a Move It group update code.");
        var ownerId = head[1]; var challenge = head[2]; var gid = head[3];
        var owner = ChatDevices.Get(ownerId);
        if (owner == null || !owner.Approved) throw new InvalidOperationException("The device that made this code is not paired with this laptop.");
        var before = ChatGroups.Get(gid);
        if (before != null && before.OwnerId != ownerId) throw new InvalidOperationException("This code is not from the owner of that group.");

        TcpClient? found = null;
        foreach (var s in parts[1].Split(',').Take(4))
        {
            if (!IPAddress.TryParse(s, out var ip) || !ChatPairNet.IsPrivate(ip)) continue;   // a code can never point this laptop at the internet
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
                var nonce = ChatId.B64(RandomNumberGenerator.GetBytes(16));
                using var rd = CancellationTokenSource.CreateLinkedTokenSource(ct); rd.CancelAfter(15_000);
                await ChatPairNet.WriteLine(ns, new { key = ChatId.B64(ChatId.PublicKey()), nonce, sig = ChatId.B64(ChatId.Sign(ReqBytes(ownerId, challenge, gid, nonce))) }, rd.Token);
                using var doc = JsonDocument.Parse(await ChatPairNet.ReadLine(ns, rd.Token, 32768));
                if (!doc.RootElement.TryGetProperty("group", out var ge) || ge.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("The owner has no update for this laptop in that group.");
                var parsed = ChatGroups.FromJson(ge.GetRawText());
                if (parsed == null || parsed.Id != gid || parsed.OwnerId != ownerId) throw new InvalidOperationException("The other device sent a different group.");
                var r = ChatGroups.Apply(parsed, out var stored);
                return (r, stored?.Name ?? before?.Name ?? parsed.Name);
            }
            catch (InvalidOperationException) { throw; }
            catch (OperationCanceledException) { throw new InvalidOperationException("The other device did not answer in time."); }
            catch { throw new InvalidOperationException("The other device sent an unexpected answer."); }
        }
    }
}
