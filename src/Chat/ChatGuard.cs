using System.Net;

namespace MoveIt;

// Local Chat, protection of the chat port against one device on the SAME network (Phase 10B). The chat port has only 8 shared places for connections that have not finished their handshake
// (each held up to 10 seconds). Before this, one device on the local network (a guest on the Wi-Fi, an infected PC) could open 8 silent connections again and again and so keep the
// paired devices out. Now, for connections from the private ranges:
//   - one address may hold at most 3 unfinished handshakes at once (so 8 places can never be used up by one address)
//   - an address whose handshakes FAILED 10 times within 5 minutes is not answered for the next 2 minutes (the failure counts only when it spoke and was not a paired device or not authentic)
// Connections from outside the private ranges have their own, stricter rules (ChatRemote.SourceOk / Failed). Nothing here weakens a check: it only closes connections earlier.
// Limit: a device that really is on the network can still make the chat slower to reach for a short time, and an address can be faked inside the same network segment (private ranges have no source proof).
public static class ChatGuard
{
    public const int MaxOpenPerAddress = 3;
    const int FailLimit = 10;
    const long FailWindowMs = 5 * 60_000, BlockMs = 2 * 60_000;
    static readonly object gate = new();
    static readonly Dictionary<string, int> open = new();
    static readonly Dictionary<string, (long Start, int Fails, long BlockedUntil)> fails = new();

    static string Key(IPAddress ip) => ChatRemote.Key(ip);

    /// true when this address may start another handshake right now; then [Leave] must be called when it ends
    public static bool Enter(IPAddress ip)
    {
        var key = Key(ip); var now = Environment.TickCount64;
        lock (gate)
        {
            if (fails.TryGetValue(key, out var f) && f.BlockedUntil > now) return false;
            open.TryGetValue(key, out var n);
            if (n >= MaxOpenPerAddress || open.Count > 1000) return false;
            open[key] = n + 1;
            return true;
        }
    }

    public static void Leave(IPAddress ip)
    {
        var key = Key(ip);
        lock (gate)
        {
            if (!open.TryGetValue(key, out var n)) return;
            if (n <= 1) open.Remove(key); else open[key] = n - 1;
        }
    }

    /// a handshake from this private address failed after it spoke
    public static void Failed(IPAddress ip)
    {
        var key = Key(ip); var now = Environment.TickCount64;
        lock (gate)
        {
            if (fails.Count > 500) foreach (var k in fails.Where(x => x.Value.BlockedUntil <= now && now - x.Value.Start > FailWindowMs).Select(x => x.Key).ToList()) fails.Remove(k);
            var has = fails.TryGetValue(key, out var f) && now - f.Start <= FailWindowMs;
            var n = (has ? f.Fails : 0) + 1; var st = has ? f.Start : now;
            fails[key] = (st, n, n >= FailLimit ? now + BlockMs : 0);
        }
    }

    /// a handshake from this address worked: its failures are forgotten
    public static void Succeeded(IPAddress ip) { lock (gate) fails.Remove(Key(ip)); }
}
