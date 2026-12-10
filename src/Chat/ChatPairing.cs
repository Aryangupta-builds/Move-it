using System.Security.Cryptography;
using System.Text;

namespace MoveIt;

// Local Chat, pairing rules, independent of the network (same rules and byte formats as the Android app).
// The invitation (QR or link) holds the host ID and a one-time challenge: no key, no secret. It lives in memory only and lasts 5 minutes.
// A valid request only becomes PENDING: nothing is authorised until the owner approves it.
// Phase 2: a version 2 invitation also names ONE group of the host (moveit://pair#2.<host>.<challenge>.<group>). The joiner signs the group too, and the
// host signs it back, so nobody can add or remove a group on the way (no downgrade to version 1, no swapping the group).
public static class ChatPairing
{
    const long LifeMs = 5 * 60_000;
    static readonly Dictionary<string, long> open = new();   // challenge -> expiry on the monotonic clock (changing the PC clock does not extend it)
    static readonly Dictionary<string, string> groupOf = new();   // challenge -> group it was made for (version 2 only)
    static readonly object gate = new();

    public sealed record Request(string PublicKey, string Name, string Platform, string Challenge, string Signature, string GroupId = "");
    public sealed record Pending(Request Request, string DeviceId, string CheckCode);

    public static string Invite(string? groupId = null)
    {
        lock (gate)
        {
            long now = Environment.TickCount64;
            foreach (var k in open.Where(x => x.Value <= now).Select(x => x.Key).ToList()) { open.Remove(k); groupOf.Remove(k); }
            var challenge = ChatId.B64(RandomNumberGenerator.GetBytes(24));
            open[challenge] = now + LifeMs;
            if (string.IsNullOrEmpty(groupId)) return "moveit://pair#1." + ChatId.DeviceId() + "." + challenge;
            groupOf[challenge] = groupId;
            return "moveit://pair#2." + ChatId.DeviceId() + "." + challenge + "." + groupId;
        }
    }

    public static void RevokeInvites() { lock (gate) { open.Clear(); groupOf.Clear(); } }

    static byte[] Signed(string hostId, string challenge, string publicKey, string name, string platform) =>
        Encoding.UTF8.GetBytes(string.Join("\n", "moveit-pair-v1", hostId, challenge, publicKey, platform, name));

    static byte[] SignedV2(string hostId, string challenge, string publicKey, string name, string platform, string groupId) =>
        Encoding.UTF8.GetBytes(string.Join("\n", "moveit-pair-v2", hostId, challenge, publicKey, platform, name, groupId));

    /// bytes the host signs in its answer when the invitation named a group (includes the group)
    public static byte[] ReplyBytesV3(string joinerId, string challenge, string name, string platform, string groupId) =>
        Encoding.UTF8.GetBytes(string.Join("\n", "moveit-pair-reply-v3", joinerId, challenge, name, platform, groupId));

    /// bytes the host signs in its answer (v2: includes the host's platform)
    public static byte[] ReplyBytes(string joinerId, string challenge, string name, string platform) =>
        Encoding.UTF8.GetBytes(string.Join("\n", "moveit-pair-reply-v2", joinerId, challenge, name, platform));

    /// joining side: (host ID, request), or null when the text is not a version 1 invitation
    public static (string HostId, Request Req)? Join(string link, string name)
    {
        var raw = link.Trim();
        const string prefix = "moveit://pair#";
        if (raw.StartsWith(prefix)) raw = raw[prefix.Length..];
        raw = raw.Replace("moveit://pair#", "");
        var p = raw.Split('.');
        var key = ChatId.B64(ChatId.PublicKey());
        var n = Clean(name);
        if (p.Length == 3 && p[0] == "1")
            return (p[1], new Request(key, n, "windows", p[2], ChatId.B64(ChatId.Sign(Signed(p[1], p[2], key, n, "windows")))));
        if (p.Length == 4 && p[0] == "2" && p[3].Length is > 0 and <= 64)
            return (p[1], new Request(key, n, "windows", p[2], ChatId.B64(ChatId.Sign(SignedV2(p[1], p[2], key, n, "windows", p[3]))), p[3]));
        return null;
    }

    /// host side: a good request uses up the challenge (a replay is refused) and waits for the owner's decision
    public static Pending? Receive(Request r)
    {
        lock (gate)
        {
            if (!open.TryGetValue(r.Challenge, out var until)) return null;
            if (until <= Environment.TickCount64) { open.Remove(r.Challenge); groupOf.Remove(r.Challenge); return null; }
            if (r.Name != Clean(r.Name) || r.Platform is not ("android" or "windows")) return null;
            // the group of the request must be exactly the group this invitation was made for (none for a version 1 invitation)
            var made = groupOf.TryGetValue(r.Challenge, out var gm) ? gm : "";
            if (made != r.GroupId) return null;
            try
            {
                var key = ChatId.Unb64(r.PublicKey);
                var hostId = ChatId.DeviceId();
                var signed = r.GroupId.Length == 0 ? Signed(hostId, r.Challenge, r.PublicKey, r.Name, r.Platform) : SignedV2(hostId, r.Challenge, r.PublicKey, r.Name, r.Platform, r.GroupId);
                if (!ChatId.Verify(key, signed, ChatId.Unb64(r.Signature))) return null;
                open.Remove(r.Challenge); groupOf.Remove(r.Challenge);
                var id = ChatId.IdOf(key);
                return new Pending(r, id, CheckCode(hostId, id, r.Challenge));
            }
            catch { return null; }
        }
    }

    /// the same 6 digits on both screens; the owner compares them before approving
    public static string CheckCode(string hostId, string joinerId, string challenge)
    {
        var h = SHA256.HashData(Encoding.UTF8.GetBytes($"{hostId}\n{joinerId}\n{challenge}"));
        int n = ((h[0] & 0x7F) << 24) | (h[1] << 16) | (h[2] << 8) | h[3];
        return (n % 1_000_000).ToString("D6");
    }

    public static string Clean(string name)
    {
        var s = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length > 40 ? s[..40] : s;
    }
}
