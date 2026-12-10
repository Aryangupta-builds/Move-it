using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat, secret relay room. A room made only from the two device IDs can be worked out by anybody who knows the IDs, who could then take the waiting place on the relay.
// The device with the SMALLER ID makes a random secret and sends it over the encrypted, authenticated chat connection ("rkey"); the other one stores it and answers "rkok".
// The secret becomes part of the room. Until both have it, the old room is used. The secrets are sealed by ChatVault like the device list.
public sealed record RoomKey(string K, bool Ok);

public static class ChatRelaySecret
{
    static readonly object gate = new();
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "relayrooms.json");

    static Dictionary<string, RoomKey> Load()
    {
        var json = ChatVault.ReadText(FilePath, "relayrooms", "list", out _);
        return json == null ? new() : JsonSerializer.Deserialize<Dictionary<string, RoomKey>>(json) ?? new();
    }

    static void Store(Dictionary<string, RoomKey> d) => ChatVault.WriteText(FilePath, "relayrooms", "list", JsonSerializer.Serialize(d));

    static bool Leads(string peer) => string.CompareOrdinal(ChatId.DeviceId(), peer) < 0;
    static string Proof(string k) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("moveit-room-key\n" + k)));

    /// the secret to put into the room, or "" while the two devices do not both have one
    public static string For(string peer)
    {
        lock (gate) { try { return Load().TryGetValue(peer, out var r) && r.Ok ? r.K : ""; } catch { return ""; } }
    }

    /// the key to send on a new connection (only the device with the smaller ID sends one), or null
    public static string? ToSend(string peer)
    {
        if (!Leads(peer)) return null;
        lock (gate)
        {
            try
            {
                var d = Load();
                if (d.TryGetValue(peer, out var r)) return r.K;
                var k = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                d[peer] = new RoomKey(k, false); Store(d);
                return k;
            }
            catch { return null; }
        }
    }

    /// a key from the device that leads: returns the proof to answer with (null = refused). changed = the room is a new one now.
    public static string? Accept(string peer, string? k, out bool changed)
    {
        changed = false;
        if (Leads(peer) || k == null || k.Length != 64 || !k.All(char.IsAsciiHexDigit)) return null;
        lock (gate)
        {
            try
            {
                var d = Load();
                if (!d.TryGetValue(peer, out var r) || r.K != k) { d[peer] = new RoomKey(k, true); Store(d); changed = true; }
                return Proof(k);
            }
            catch { return null; }
        }
    }

    /// the other device stored our key. true = the room is a new one now.
    public static bool Confirm(string peer, string? proof)
    {
        if (!Leads(peer)) return false;
        lock (gate)
        {
            try
            {
                var d = Load();
                if (!d.TryGetValue(peer, out var r) || r.Ok || proof != Proof(r.K)) return false;
                d[peer] = r with { Ok = true }; Store(d);
                return true;
            }
            catch { return false; }
        }
    }

    public static void Forget(string peer)
    {
        lock (gate) { try { var d = Load(); if (d.Remove(peer)) Store(d); } catch { } }
    }
}
