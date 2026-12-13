namespace MoveIt;

// Phase 9: abuse protection of one LinkShare, per visitor address (the address LinkShare.ClientIp gives: the real visitor through the tunnel or the LAN door).
// - Allow(): at most RequestsPerMinute requests per address per minute (a page with many thumbnails still fits), then a one-minute pause.
// - Bad(): a wrong link address (wrong token). 20 in a minute = that address is paused for 5 minutes. A random token cannot be guessed (256 bits); this only stops floods.
// - Password: 5 wrong passwords in a row from one address = locked for 1 minute, then 2, 4, 8 ... up to 15 minutes. A correct password resets it.
//   30 wrong passwords in a minute from all addresses together = every login waits 1 minute.
// The numbers are real counters shown to the owner (Blocked ...), nothing is made up. All memory is bounded (old addresses are dropped).
internal sealed class ShareGuard
{
    public const int RequestsPerMinute = 1500, BadPerMinute = 20, PasswordTries = 5, PasswordTriesAll = 30;
    const int MaxEntries = 4000;
    sealed class E { public long Win, Seen, BlockedUntil, PwLockedUntil; public int Reqs, Bad, PwFails, PwLevel; }
    readonly Dictionary<string, E> map = new();
    long rateLimited, badLinks, wrongPasswords;
    long allWin, allLockedUntil; int allFails;   // wrong passwords from all addresses together (use inside lock)

    public long RateLimited => Interlocked.Read(ref rateLimited);
    public long BadLinks => Interlocked.Read(ref badLinks);
    public long WrongPasswords => Interlocked.Read(ref wrongPasswords);

    static long Now => Environment.TickCount64;

    E Get(string ip)   // call inside lock
    {
        if (!map.TryGetValue(ip, out var e))
        {
            if (map.Count >= MaxEntries)
            {
                long old = Now - 10 * 60_000;
                foreach (var k in map.Where(kv => kv.Value.Seen < old && kv.Value.BlockedUntil < Now && kv.Value.PwLockedUntil < Now).Select(kv => kv.Key).ToList()) map.Remove(k);
                if (map.Count >= MaxEntries) map.Clear();   // under a flood from thousands of addresses: start over rather than grow
            }
            map[ip] = e = new E { Win = Now };
        }
        e.Seen = Now; return e;
    }

    // false = this address is paused (answer 429 with Retry-After)
    public bool Allow(string ip, out int retryAfter)
    {
        lock (map)
        {
            var e = Get(ip); long now = Now; retryAfter = 0;
            if (now < e.BlockedUntil) { retryAfter = (int)Math.Max(1, (e.BlockedUntil - now) / 1000); Interlocked.Increment(ref rateLimited); return false; }
            if (now - e.Win >= 60_000) { e.Win = now; e.Reqs = 0; e.Bad = 0; }
            if (++e.Reqs > RequestsPerMinute) { e.BlockedUntil = now + 60_000; retryAfter = 60; Interlocked.Increment(ref rateLimited); return false; }
            return true;
        }
    }

    public void Bad(string ip)
    {
        Interlocked.Increment(ref badLinks);
        lock (map) { var e = Get(ip); if (++e.Bad >= BadPerMinute) { e.BlockedUntil = Now + 5 * 60_000; e.Bad = 0; } }
    }

    public bool PwLocked(string ip, out int retryAfter)
    {
        lock (map) { var e = Get(ip); long now = Now; long until = Math.Max(e.PwLockedUntil, allLockedUntil); retryAfter = now < until ? (int)Math.Max(1, (until - now) / 1000) : 0; return retryAfter > 0; }
    }

    public void PwFail(string ip)
    {
        Interlocked.Increment(ref wrongPasswords);
        lock (map)
        {
            var e = Get(ip);
            if (Now - allWin >= 60_000) { allWin = Now; allFails = 0; }
            if (++allFails >= PasswordTriesAll) { allLockedUntil = Now + 60_000; allFails = 0; }   // many addresses guessing at once
            if (++e.PwFails >= PasswordTries) { e.PwFails = 0; e.PwLevel = Math.Min(e.PwLevel + 1, 5); e.PwLockedUntil = Now + Math.Min(60_000L << (e.PwLevel - 1), 15 * 60_000L); }
        }
    }

    public void PwOk(string ip) { lock (map) { var e = Get(ip); e.PwFails = 0; e.PwLevel = 0; e.PwLockedUntil = 0; } }

    // the owner changed or removed the password: nobody stays locked out of the new one
    public void ResetPasswords() { lock (map) { allFails = 0; allLockedUntil = 0; foreach (var e in map.Values) { e.PwFails = 0; e.PwLevel = 0; e.PwLockedUntil = 0; } } }
}
