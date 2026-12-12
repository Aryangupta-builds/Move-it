using System.Collections.Concurrent;
using System.Net;

namespace MoveIt;

// Slows down guessing of the pairing code: after 10 wrong tries from one address it is refused for 5 minutes.
// When the guessed code is known, repeating the same wrong code (a phone page polling with an old code) counts once.
public static class PairGuard
{
    const int Max = 10;
    static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    sealed class Entry { public DateTime Start = DateTime.UtcNow; public int Count; public HashSet<string> Seen = new(); }
    static readonly ConcurrentDictionary<string, Entry> map = new();

    static string Key(EndPoint? e) => (e as IPEndPoint)?.Address.ToString() ?? "?";

    // /pair: after a "no" or no answer, the same address waits before it can put another question on the screen (30 s, doubling, at most 10 min)
    static readonly ConcurrentDictionary<string, (int strikes, DateTime until)> asks = new();
    public static bool CoolingDown(EndPoint? from) => asks.TryGetValue(Key(from), out var x) && DateTime.UtcNow < x.until;
    public static void Asked(EndPoint? from, bool allowed)
    {
        var k = Key(from);
        if (allowed) { asks.TryRemove(k, out _); return; }
        if (asks.Count >= 1000) asks.TryRemove(asks.MinBy(x => x.Value.until).Key, out _);
        int n = asks.TryGetValue(k, out var old) && DateTime.UtcNow - old.until < TimeSpan.FromMinutes(10) ? Math.Min(old.strikes + 1, 6) : 1;
        asks[k] = (n, DateTime.UtcNow.AddSeconds(Math.Min(30 << (n - 1), 600)));
    }

    public static bool Blocked(EndPoint? from)
    {
        var k = Key(from);
        if (!map.TryGetValue(k, out var x)) return false;
        if (DateTime.UtcNow - x.Start > Window) { map.TryRemove(k, out _); return false; }
        lock (x) return x.Count >= Max;
    }

    public static void Failed(EndPoint? from, string? guess = null)
    {
        // the internet tunnel arrives from this computer itself and uses a long random code: blocking it would block every visitor
        if (from is IPEndPoint ip && IPAddress.IsLoopback(ip.Address)) return;
        if (map.Count > 1000) map.Clear();
        var x = map.GetOrAdd(Key(from), _ => new Entry());
        lock (x)
        {
            if (DateTime.UtcNow - x.Start > Window) { x.Start = DateTime.UtcNow; x.Count = 0; x.Seen.Clear(); }
            if (guess != null && (x.Count >= Max || !x.Seen.Add(guess))) return;
            x.Count++;
        }
    }
}
