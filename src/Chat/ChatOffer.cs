using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat, "Join server > Show my QR". A laptop cannot scan a QR code, so the laptop SHOWS one and the phone (or another laptop) scans or pastes it.
// The offer holds this device's ID, a one-time token and where to connect: no key, no secret. The scanning device first checks that the
// answer really comes from the device named in the offer (signature), then hands over its own one-time invitation. After that the normal
// pairing runs, with the scanning device as the owner: it must approve, and both screens show the same 6 digits.
// Phase 2 (groups) will put the group in that invitation, so the same flow adds a laptop to a group.
public static class ChatOffer
{
    const string Hello = "moveit-offer-v1";
    static readonly object gate = new();
    static TcpListener? listener;
    static CancellationTokenSource? cts;

    static byte[] ProofBytes(string token, string nonce) => Encoding.UTF8.GetBytes("moveit-offer-proof-v1\n" + token + "\n" + nonce);

    // Phase 10A: the device that sends the invitation must PROVE that it scanned this QR (only the QR holds the token). Without it any device on the network that found the port in
    // its five minutes could hand this laptop an invitation of its own. The proof is HMAC-SHA256 with the token as key over the fresh nonce and the invitation, so it cannot be reused.
    static string OfferMac(string token, string nonce, string invite) =>
        ChatId.B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes("moveit-offer-invite-v1\n" + nonce + "\n" + invite)));

    /// Returns the link for the QR (null: no usable network). [onInvite] gets the owner's invitation (called once, from a background thread).
    public static string? Host(Action<string> onInvite)
    {
        lock (gate)
        {
            StopLocked();
            var ips = ChatPairNet.LanIps();
            if (ips.Count == 0) return null;
            var token = ChatId.B64(RandomNumberGenerator.GetBytes(24));
            var l = new TcpListener(IPAddress.Any, 0); l.Start();
            var c = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            listener = l; cts = c;
            _ = Task.Run(() => Serve(l, c.Token, token, onInvite));
            return "moveit://join#1." + ChatId.DeviceId() + "." + token + "|" + string.Join(",", ips) + "|" + ((IPEndPoint)l.LocalEndpoint).Port;
        }
    }

    public static void Stop() { lock (gate) StopLocked(); }

    static void StopLocked()
    {
        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        cts = null; listener = null;
    }

    static async Task Serve(TcpListener l, CancellationToken ct, string token, Action<string> onInvite)
    {
        int bad = 0;
        string? invite = null;
        try
        {
            while (!ct.IsCancellationRequested && bad < 10 && invite == null)   // ten bad tries close the offer
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(ct); } catch { break; }
                using (c)
                {
                    if (c.Client.RemoteEndPoint is not IPEndPoint ep || !ChatPairNet.IsPrivate(ep.Address)) { bad++; continue; }
                    invite = await Handle(c, token, ct);
                    if (invite == null) bad++;
                }
            }
        }
        catch { }
        finally { lock (gate) { if (listener == l) StopLocked(); else try { l.Stop(); } catch { } } }
        if (invite != null) { try { onInvite(invite); } catch { } }
    }

    static async Task<string?> Handle(TcpClient c, string token, CancellationToken ct)
    {
        try
        {
            var ns = c.GetStream();
            using var rd = CancellationTokenSource.CreateLinkedTokenSource(ct); rd.CancelAfter(10_000);
            string? nonce;
            using (var hello = JsonDocument.Parse(await ChatPairNet.ReadLine(ns, rd.Token)))
            {
                if (hello.RootElement.GetProperty("hello").GetString() != Hello) return null;
                nonce = hello.RootElement.GetProperty("nonce").GetString();
                if (string.IsNullOrEmpty(nonce) || nonce.Length > 64) return null;
                await ChatPairNet.WriteLine(ns, new { key = ChatId.B64(ChatId.PublicKey()), sig = ChatId.B64(ChatId.Sign(ProofBytes(token, nonce))) }, rd.Token);
            }
            using var inv = JsonDocument.Parse(await ChatPairNet.ReadLine(ns, rd.Token));
            var link = inv.RootElement.GetProperty("invite").GetString();
            var mac = inv.RootElement.TryGetProperty("mac", out var mp) && mp.ValueKind == JsonValueKind.String ? mp.GetString() : null;
            if (link == null || mac == null || link.Length > 1000 || !(link.StartsWith("moveit://pair#1.") || link.StartsWith("moveit://pair#2."))) return null;
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(OfferMac(token, nonce!, link)), Encoding.UTF8.GetBytes(mac)) ? link : null;   // only the device that scanned this QR knows the token
        }
        catch { return null; }
    }

    /// owner side: [offer] is the text of the other device's QR. Sends [invite] (this device's one-time invitation) after checking who answers.
    public static async Task Push(string offer, string invite, CancellationToken ct)
    {
        var parts = offer.Trim().Split('|');
        const string prefix = "moveit://join#";
        var head = parts[0].StartsWith(prefix) ? parts[0][prefix.Length..].Split('.') : Array.Empty<string>();
        if (parts.Length != 3 || head.Length != 3 || head[0] != "1" || !int.TryParse(parts[2], out var port) || port < 1 || port > 65535)
            throw new InvalidOperationException("This is not a Move It chat code.");
        TcpClient? found = null;
        foreach (var s in parts[1].Split(',').Take(4))
        {
            if (!IPAddress.TryParse(s, out var ip) || !ChatPairNet.IsPrivate(ip)) continue;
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
                using var rd = CancellationTokenSource.CreateLinkedTokenSource(ct); rd.CancelAfter(10_000);
                var nonce = ChatId.B64(RandomNumberGenerator.GetBytes(16));
                await ChatPairNet.WriteLine(ns, new { hello = Hello, nonce }, rd.Token);
                using var doc = JsonDocument.Parse(await ChatPairNet.ReadLine(ns, rd.Token));
                var key = ChatId.Unb64(doc.RootElement.GetProperty("key").GetString()!);
                if (ChatId.IdOf(key) != head[1] || !ChatId.Verify(key, ProofBytes(head[2], nonce), ChatId.Unb64(doc.RootElement.GetProperty("sig").GetString()!)))
                    throw new InvalidOperationException("That code did not come from a Move It device.");
                await ChatPairNet.WriteLine(ns, new { invite, mac = OfferMac(head[2], nonce, invite) }, rd.Token);
            }
            catch (InvalidOperationException) { throw; }
            catch (OperationCanceledException) { throw new InvalidOperationException("The other device did not answer in time."); }
            catch { throw new InvalidOperationException("The other device sent an unexpected answer."); }
        }
    }
}
