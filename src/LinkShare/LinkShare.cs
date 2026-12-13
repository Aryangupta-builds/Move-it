using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Windows.Graphics.Imaging;

namespace MoveIt;

// SEND > "Share with a link". This laptop is the server. Files are streamed straight from disk; nothing is uploaded anywhere.
// The server listens on 127.0.0.1 only (nobody on the Wi-Fi can reach it). QuickTunnel.cs (cloudflared) forwards the public https address to it ("Share globally").
// "Share locally": the same server, no tunnel. LanRelay.cs listens on one private address of this laptop and passes the requests to it (LanAddress, see below).
// Rules: long random token in the path, link expires, Stop() kills it at once, optional password, ONLY the chosen files are served
// (files are addressed by number, never by path, so ../ tricks have nothing to work with), Range requests (resume) for single files, streamed ZIP for "all".
// The pages the visitor sees (files, password, link stopped) are built at the bottom of this file; the same HTML and CSS live in ShareLink.kt on the phone.
public sealed class ShareItem
{
    public string Path = "", Rel = ""; public long Size;
    public bool Reparse;    // the file was a link / cloud placeholder when it was shared; if that changes (swapped for a link to another file) it is not sent
    public long Modified;   // last write time (UTC ticks) when the share was made; 0 = unknown. A file that no longer matches Size + Modified is NOT sent (it would be a mix of old and new bytes)
}

public sealed class ShareDl
{
    public int Id; public string Name = "", Ip = "", Note = ""; public long Sent, Total; public bool Done, Failed, ToEnd; public DateTime Started = DateTime.UtcNow;
}

// real counts for the owner's screen; Completed = requests that reached the end of a file (or the whole ZIP)
public sealed record ShareStats(int Active, int Completed, int Failed, long Sent, int Visitors);

public sealed class LinkShare
{
    // Limits and why they exist (Phase 8). None of them is a limit on the SIZE of a file.
    public const int MaxFiles = 20000;     // files per link: memory of the owner's list and of the visitor's page; a bigger folder is cut here (the owner is told)
    public const int MaxParallel = 8;      // downloads at once: open file handles, disk reads, upload bandwidth of this laptop
    public const int MaxPerClient = 4;     // downloads at once from ONE visitor address, so one visitor cannot use up all places
    const int MaxSeqFiles = 500;
    public string Token { get; private set; } = Base64Url(RandomNumberGenerator.GetBytes(32));   // 256 bits; RenewLink() replaces it
    CancellationTokenSource linkCts = new();   // cancelled when the link is replaced: downloads started with the old link end (never disposed: late requests may still read it)
    readonly ConcurrentDictionary<string, long> visitors = new();   // visitor address -> last request (only requests that passed the link and password checks)
    public int Port { get; private set; }
    public DateTime ExpiresUtc { get; }
    public IReadOnlyList<ShareItem> Items { get; }
    public bool Stopped => stopped;
    public Action? Ended;   // raised once: Stop() (the server and the tunnel are closed)
    // "Share locally": set LanAddress (a private IPv4 address of the Wi-Fi/Ethernet card, from LanRelay.PickAdapter) BEFORE Start(). The link is then http://<LanAddress>:<LanPort>/s/<token>/,
    // reachable only from private network addresses, plain HTTP (NOT encrypted), and no tunnel is ever started for it. null = "Share globally" (loopback + tunnel, as before).
    public IPAddress? LanAddress { get; set; }
    public bool LocalMode => LanAddress != null;
    public string LanUrl => relay == null ? "" : $"http://{relay.Address}:{relay.Port}/s/{Token}/";
    public Action? LanLost;   // the network address of the local link is gone (Wi-Fi changed, cable pulled): the link cannot work any more
    LanRelay? relay;
    public Action? Expired;   // raised once: all files were sent, or the time ran out. The link already shows "expired"; the server stays up only for the grace time below
    public TimeSpan KeepAfterDone { get; set; }   // "turn off when all files are downloaded": how long the link keeps working after the last file was sent (zero = a few seconds)
    public TimeSpan Grace { get; set; } = TimeSpan.FromMinutes(10);   // how long the server stays on after expiry, only to show the "This link has been expired" page (also on refresh)
    public bool IsExpired => expiredFlag == 1;
    int expiredFlag;

    // "Turn off the server when all files are downloaded".
    // A file counts as downloaded when this computer has sent it from the first byte to the last (one download, or a resumed one that continues where the earlier part ended);
    // the ZIP counts every file once it has been sent completely. Then the link turns off after a short wait (so the last visitor's connection can finish).
    // Bytes "sent" means handed to the network by this computer; the visitor's own save is not something Move It can see.
    public bool StopWhenDone { get; set; }
    readonly object doneLock = new();
    long[] prefix = Array.Empty<long>(); bool[] fileDone = Array.Empty<bool>();
    int finishing;

    readonly string deviceName;
    volatile byte[]? pwHash;   // can change while sharing (SetPassword)
    readonly byte[] pwSalt = RandomNumberGenerator.GetBytes(16);
    byte[] HashPassword(string pw) => Rfc2898DeriveBytes.Pbkdf2(pw, pwSalt, 100_000, HashAlgorithmName.SHA256, 32);
    readonly Dictionary<string, long> sessions = new();   // session id -> last use (for least-recently-used eviction)
    const long SessionIdleMs = 2L * 60 * 60 * 1000;   // a password session ends after 2 hours without a request
    readonly ShareGuard guard = new();
    readonly SemaphoreSlim loginSlots = new(2);        // password checks (PBKDF2) running at once: a flood of logins cannot use up the CPU
    public (long WrongLinks, long WrongPasswords, long RateLimited) Blocked() => (guard.BadLinks, guard.WrongPasswords, guard.RateLimited);
    readonly ConcurrentDictionary<int, ShareDl> dls = new();
    readonly SemaphoreSlim slots = new(MaxParallel);
    readonly Dictionary<string, int> perClient = new();   // visitor address -> running downloads (lock it)
    readonly object pruneLock = new();
    long baseSent; int baseDone, baseFailed;              // totals of old finished downloads that were dropped from the list (see Prune)
    readonly ConcurrentDictionary<int, (string Etag, string Hex)> hashes = new();
    readonly SemaphoreSlim hashSlot = new(1);             // one SHA-256 calculation at a time (disk and CPU)
    HttpListener? l;
    Timer? expiry;
    volatile bool stopped;
    int dlId;

    public LinkShare(IEnumerable<ShareItem> items, string deviceName, string password, TimeSpan life)
    {
        Items = items.ToList(); this.deviceName = deviceName;
        pwHash = string.IsNullOrEmpty(password) ? null : HashPassword(password);
        ExpiresUtc = DateTime.UtcNow + life;
        prefix = new long[Items.Count]; fileDone = new bool[Items.Count];
    }

    void MarkSent(int idx, long start, long sent, long len)
    {
        bool all;
        lock (doneLock)
        {
            if (idx < 0 || idx >= fileDone.Length) return;
            if (start <= prefix[idx]) prefix[idx] = Math.Max(prefix[idx], start + sent);   // only a part that continues the already sent beginning counts
            if (prefix[idx] >= len) fileDone[idx] = true;
            all = fileDone.All(x => x);
        }
        if (all) AllSent();
    }

    long stopsAt;   // ticks (UTC) of the planned turn-off after the last download, 0 = none
    public TimeSpan? StopsIn { get { long t = Interlocked.Read(ref stopsAt); return t == 0 ? null : TimeSpan.FromTicks(Math.Max(0, t - DateTime.UtcNow.Ticks)); } }
    public void KeepSharing() { StopWhenDone = false; Interlocked.Exchange(ref stopsAt, 0); }

    void AllSent()
    {
        if (!StopWhenDone || stopped || Interlocked.Exchange(ref finishing, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            // a short wait even for "Right away", so the last connection can finish; a new download cancels the countdown and it starts again afterwards
            var wait = KeepAfterDone > TimeSpan.FromSeconds(2) ? KeepAfterDone : TimeSpan.FromSeconds(2);
            DateTime? due = null;
            while (!stopped && StopWhenDone)
            {
                if (ActiveCount > 0) due = null;
                else due ??= DateTime.UtcNow + wait;
                Interlocked.Exchange(ref stopsAt, due?.Ticks ?? 0);
                if (due != null && DateTime.UtcNow >= due) break;
                await Task.Delay(500);
            }
            Interlocked.Exchange(ref stopsAt, 0);
            if (StopWhenDone) Expire(TimeSpan.FromSeconds(relay != null ? 5 : 30));   // new visitors are refused at once; the short wait lets the last bytes arrive (longer through the tunnel)
        });
    }

    // the link is finished (all files sent, or time is up): every visit now gets the "expired" page; after the grace time the server and the tunnel close.
    // Why not Stop() at once: when the tunnel is closed Cloudflare shows its own "Error 1033" page, and this computer can no longer say anything.
    void Expire(TimeSpan? after = null)
    {
        if (stopped || Interlocked.Exchange(ref expiredFlag, 1) == 1) return;
        try { expiry?.Dispose(); } catch { }
        try { Expired?.Invoke(); } catch { }
        var g = after ?? (Grace < TimeSpan.Zero ? TimeSpan.Zero : Grace);
        _ = Task.Run(async () =>
        {
            await Task.Delay(g);
            for (int i = 0; after != null && i < 240 && !stopped && (relay?.Connections ?? 0) > 0; i++) await Task.Delay(500);   // a local visitor is still receiving
            Stop();
        });
    }

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ---------- owner: replace the link, numbers for the screen ----------
    // The old link and QR code stop working at once, its downloads are cut and passwords must be typed again. Files, expiry and password stay.
    public void RenewLink()
    {
        if (stopped || expiredFlag == 1) return;
        Token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var old = linkCts; linkCts = new CancellationTokenSource();
        try { old.Cancel(); } catch (AggregateException) { }
        lock (sessions) sessions.Clear();
        visitors.Clear();
    }

    public ShareStats Stats()
    {
        var all = dls.Values.ToList(); long recent = Environment.TickCount64 - 120_000;
        return new(all.Count(d => !d.Done && !d.Failed), all.Count(d => d.Done && d.ToEnd) + baseDone, all.Count(d => d.Failed) + baseFailed, all.Sum(d => d.Sent) + baseSent, visitors.Count(v => v.Value >= recent));
    }

    // ---------- what is shared ----------
    // files and folders chosen by the person -> flat list with a relative name for each file (folders keep their structure, names stay unique)
    public static List<ShareItem> Collect(IEnumerable<string> paths)
    {
        var list = new List<ShareItem>(); var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Unique(string rel)
        {
            if (used.Add(rel)) return rel;
            string dir = Path.GetDirectoryName(rel) ?? "", name = Path.GetFileNameWithoutExtension(rel), ext = Path.GetExtension(rel);
            for (int i = 2; ; i++) { var c = Path.Combine(dir, $"{name} ({i}){ext}"); if (used.Add(c)) return c; }
        }
        foreach (var p in paths)
        {
            try
            {
                if (File.Exists(p)) { var fi = new FileInfo(p); list.Add(new ShareItem { Path = fi.FullName, Rel = Unique(fi.Name), Size = fi.Length, Modified = fi.LastWriteTimeUtc.Ticks, Reparse = (fi.Attributes & FileAttributes.ReparsePoint) != 0 }); }
                else if (Directory.Exists(p))
                {
                    var root = new DirectoryInfo(p);
                    var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (var f in root.EnumerateFiles("*", opt))
                    {
                        if (list.Count >= MaxFiles) break;
                        list.Add(new ShareItem { Path = f.FullName, Rel = Unique(Path.Combine(root.Name, Path.GetRelativePath(root.FullName, f.FullName))), Size = f.Length, Modified = f.LastWriteTimeUtc.Ticks, Reparse = false });
                    }
                }
            }
            catch { }
            if (list.Count >= MaxFiles) break;
        }
        return list;
    }

    // ---------- start / stop ----------
    public void Start()
    {
        for (int attempt = 1; ; attempt++)   // another program can take the free port between asking for it and using it: try again
        {
            var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); Port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            var h = new HttpListener(); h.Prefixes.Add($"http://127.0.0.1:{Port}/");   // a loopback prefix needs no administrator rights
            try { h.Start(); l = h; break; }
            catch (HttpListenerException) when (attempt < 3) { try { h.Close(); } catch { } }
        }
        _ = Task.Run(Loop);
        if (LanAddress != null)
        {
            try { var r = new LanRelay(LanAddress, Port); r.AddressLost = () => { try { LanLost?.Invoke(); } catch { } }; r.Start(); relay = r; }
            catch (Exception ex) { stopped = true; try { l.Abort(); } catch { } throw new InvalidOperationException("Could not open the local link on " + LanAddress + ". " + ex.Message); }
        }
        var left = ExpiresUtc - DateTime.UtcNow; if (left < TimeSpan.FromSeconds(1)) left = TimeSpan.FromSeconds(1);
        expiry = new Timer(_ => Expire(), null, left, Timeout.InfiniteTimeSpan);
    }

    public void Stop()
    {
        if (stopped) return; stopped = true;
        try { expiry?.Dispose(); } catch { }
        try { relay?.Dispose(); } catch { }   // the local door closes first
        try { l?.Abort(); } catch { }   // Abort (not Stop) also drops the connections that are still downloading
        lock (sessions) sessions.Clear();
        try { Ended?.Invoke(); } catch { }
    }

    // one entry per file + visitor: the running one wins, otherwise the newest (so the screen shows one row per file, not one per request)
    public List<ShareDl> Downloads() => dls.Values.GroupBy(d => d.Name + "|" + d.Ip)
        .Select(g => g.OrderBy(d => d.Done || d.Failed ? 1 : 0).ThenByDescending(d => d.Started).First())
        .OrderByDescending(d => d.Started).Take(12).ToList();

    public bool HasPassword => pwHash != null;

    // turn the password on, change it, or remove it (empty text) without stopping the link; everybody who was let in has to log in again
    public void SetPassword(string password)
    {
        pwHash = string.IsNullOrEmpty(password) ? null : HashPassword(password);
        lock (sessions) sessions.Clear();
        guard.ResetPasswords();
    }
    public int ActiveCount => dls.Values.Count(d => !d.Done && !d.Failed);

    // ---------- server ----------
    async Task Loop()
    {
        while (!stopped)
        {
            HttpListenerContext c;
            try { c = await l!.GetContextAsync(); } catch { break; }
            _ = Task.Run(() => Handle(c));
        }
    }

    static async Task Text(HttpListenerResponse rs, int code, string text, string type = "text/plain")
    {
        try
        {
            var b = Encoding.UTF8.GetBytes(text); rs.StatusCode = code; rs.ContentType = type + "; charset=utf-8"; rs.ContentLength64 = b.Length;
            await rs.OutputStream.WriteAsync(b); rs.Close();
        }
        catch { try { rs.Abort(); } catch { } }
    }

    static void Harden(HttpListenerResponse rs)
    {
        rs.AddHeader("Cache-Control", "no-store"); rs.AddHeader("X-Content-Type-Options", "nosniff");
        rs.AddHeader("Referrer-Policy", "no-referrer"); rs.AddHeader("X-Robots-Tag", "noindex, nofollow");
        rs.AddHeader("X-Frame-Options", "DENY"); rs.AddHeader("Permissions-Policy", "camera=(), microphone=(), geolocation=(), payment=(), usb=()"); rs.AddHeader("Cross-Origin-Opener-Policy", "same-origin");
        rs.AddHeader("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; form-action 'self'; base-uri 'none'; frame-ancestors 'none'");
    }

    static bool IsHttps(HttpListenerRequest rq) => string.Equals(rq.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase);

    bool TokenOk(string t) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(t), Encoding.UTF8.GetBytes(Token));

    // global link: the tunnel puts the visitor in CF-Connecting-IP. Local link: only LanRelay sets X-MoveIt-Client (it removes any copy a visitor sends); CF-Connecting-IP is not trusted there.
    string ClientIp(HttpListenerRequest rq) => LocalMode ? rq.Headers["X-MoveIt-Client"] ?? rq.RemoteEndPoint?.Address.ToString() ?? "" : rq.Headers["CF-Connecting-IP"] ?? rq.RemoteEndPoint?.Address.ToString() ?? "";

    async Task Handle(HttpListenerContext c)
    {
        var rq = c.Request; var rs = c.Response;
        try
        {
            Harden(rs);
            var visitor = ClientIp(rq);
            if (!guard.Allow(visitor, out var pause)) { rs.AddHeader("Retry-After", pause.ToString()); await Text(rs, 429, "Too many requests. Wait a moment and try again."); return; }   // before anything else is looked at
            var link = linkCts.Token;   // read before the address is checked (see RenewLink)
            // https only: if the tunnel says the visitor came in over plain http, send them to https
            var proto = rq.Headers["X-Forwarded-Proto"];
            if (proto != null && proto.Equals("http", StringComparison.OrdinalIgnoreCase) && rq.Headers["Host"] is string host && rq.RawUrl != null)
            { rs.StatusCode = 308; rs.AddHeader("Location", "https://" + host + rq.RawUrl); rs.Close(); return; }

            var segs = (rq.Url?.AbsolutePath ?? "/").Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length < 2 || segs[0] != "s" || !TokenOk(segs[1])) { if (segs.Length >= 2 && segs[0] == "s") guard.Bad(visitor); await Text(rs, 404, BrandPages.NotFound(), "text/html"); return; }   // a wrong address says nothing (the page names nothing of this share)
            if (stopped || expiredFlag == 1 || DateTime.UtcNow >= ExpiresUtc) { await Text(rs, 410, ExpiredPage(), "text/html"); return; }   // only someone who has the real token sees "stopped"
            string rest = segs.Length > 2 ? segs[2] : "";
            bool get = rq.HttpMethod == "GET" || rq.HttpMethod == "HEAD";

            if (rest == "login" && rq.HttpMethod == "POST" && pwHash != null) { await Login(rq, rs); return; }
            if (!get) { await Text(rs, 405, "Not allowed"); return; }
            bool https = string.Equals(rq.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase);
            if (pwHash != null && !HasSession(rq)) { await Text(rs, 200, LoginPage(false, "", https), "text/html"); return; }

            if (visitors.Count > 500) visitors.Clear();
            visitors[ClientIp(rq)] = Environment.TickCount64;

            if (rest == "")
            {
                string? nonce = null;
                if (Items.Count >= 2 && Items.Count <= MaxSeqFiles)   // the one-by-one download needs a small script: allowed only on this page, only with this random nonce
                {
                    nonce = Base64Url(RandomNumberGenerator.GetBytes(16));
                    rs.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; form-action 'self'; base-uri 'none'; frame-ancestors 'none'; script-src 'nonce-" + nonce + "'; connect-src 'self'";
                }
                await Text(rs, 200, Page(nonce), "text/html"); return;
            }
            if (rest == "st" && segs.Length == 3 && int.TryParse(rq.QueryString["i"], out var si) && si >= 0 && si < Items.Count) { await Text(rs, 200, Status(rq, si), "application/json"); return; }
            if (rest == "f" && segs.Length == 4 && int.TryParse(segs[3], out var idx) && idx >= 0 && idx < Items.Count) { await File1(rq, rs, idx, link); return; }
            if (rest == "h" && segs.Length == 4 && int.TryParse(segs[3], out var hi) && hi >= 0 && hi < Items.Count) { await Hash(rq, rs, hi, link); return; }
            if (rest == "t" && segs.Length == 4 && int.TryParse(segs[3], out var ti) && ti >= 0 && ti < Items.Count) { await Thumb(rq, rs, ti); return; }
            if (rest == "zip" && segs.Length == 3) { await Zip(rq, rs, link); return; }
            await Text(rs, 404, BrandPages.NotFound(), "text/html");
        }
        catch { try { rs.Abort(); } catch { } }
    }

    // ---------- progress of one file for the web page (only counts + flags, for the visitor that asks) ----------
    string Status(HttpListenerRequest rq, int idx)
    {
        var ip = ClientIp(rq); var name = Items[idx].Rel; ShareDl? best = null;
        foreach (var d in dls.Values)
        {
            if (d.Name != name || d.Ip != ip) continue;
            bool run = !d.Done && !d.Failed, bRun = best != null && !best.Done && !best.Failed;
            if (best == null || (run && !bRun) || (run == bRun && d.Id > best.Id)) best = d;
        }
        if (best == null) return "{\"id\":0,\"s\":0,\"t\":0,\"d\":0,\"f\":0}";
        return "{\"id\":" + best.Id + ",\"s\":" + best.Sent + ",\"t\":" + best.Total + ",\"d\":" + (best.Done ? 1 : 0) + ",\"f\":" + (best.Failed ? 1 : 0) + "}";
    }

    // ---------- download places, file checks (Phase 8) ----------
    // a place for one download: a free one overall AND under the per-visitor limit. false = the answer was already sent
    async Task<bool> TryEnter(HttpListenerResponse rs, string ip)
    {
        bool mine;
        lock (perClient) { perClient.TryGetValue(ip, out var n); mine = n < MaxPerClient; if (mine) perClient[ip] = n + 1; }
        if (!mine) { rs.AddHeader("Retry-After", "5"); await Text(rs, 429, "Too many downloads from your connection at once. Wait for one to finish."); return false; }
        if (!await slots.WaitAsync(0)) { Leave(ip, false); rs.AddHeader("Retry-After", "5"); await Text(rs, 503, "Too many downloads at once. Try again in a moment."); return false; }
        return true;
    }

    void Leave(string ip, bool slot = true)
    {
        if (slot) { try { slots.Release(); } catch (SemaphoreFullException) { } }
        lock (perClient) { if (perClient.TryGetValue(ip, out var n)) { if (n <= 1) perClient.Remove(ip); else perClient[ip] = n - 1; } }
    }

    // the file on disk is still the one that was shared (same size and time). Items without a time (older callers) are not checked.
    static bool Unchanged(ShareItem it)
    {
        if (it.Modified == 0) return true;
        try { var f = new FileInfo(it.Path); return f.Exists && f.Length == it.Size && f.LastWriteTimeUtc.Ticks == it.Modified && ((f.Attributes & FileAttributes.ReparsePoint) != 0) == it.Reparse; }
        catch { return false; }
    }

    // a long-running share must not grow the list of finished downloads without end: the oldest finished ones are dropped, but their numbers stay in the totals
    void Prune()
    {
        if (dls.Count <= 2000) return;
        lock (pruneLock)
        {
            if (dls.Count <= 2000) return;
            foreach (var d in dls.Values.Where(x => x.Done || x.Failed).OrderBy(x => x.Started).Take(dls.Count - 1500).ToList())
                if (dls.TryRemove(d.Id, out _)) { baseSent += d.Sent; if (d.Done && d.ToEnd) baseDone++; else if (d.Failed) baseFailed++; }
        }
    }

    // SHA-256 of one file, on request (the visitor compares it with the file they saved). One at a time, never loads the file into memory.
    async Task Hash(HttpListenerRequest rq, HttpListenerResponse rs, int idx, CancellationToken link)
    {
        var it = Items[idx];
        if (!Unchanged(it)) { await Text(rs, 409, "This file was changed or removed on the laptop after sharing started."); return; }
        var fi = new FileInfo(it.Path); if (!fi.Exists) { await Text(rs, 404, "This file is gone from the laptop."); return; }
        string etag = $"\"{fi.Length:x}-{fi.LastWriteTimeUtc.Ticks:x}\"";
        if (!hashes.TryGetValue(idx, out var h) || h.Etag != etag)
        {
            var ip = ClientIp(rq);
            if (!await TryEnter(rs, ip)) return;
            try
            {
                if (!await hashSlot.WaitAsync(0)) { rs.AddHeader("Retry-After", "10"); await Text(rs, 503, "Another checksum is being calculated. Try again in a moment."); return; }
                try
                {
                    using var sha = SHA256.Create();
                    using var fs = new FileStream(fi.FullName, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 0, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });
                    var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
                    try
                    {
                        int n;
                        while (!stopped && !link.IsCancellationRequested && (n = await fs.ReadAsync(buf.AsMemory(0, 1 << 20))) > 0) sha.TransformBlock(buf, 0, n, null, 0);
                        if (stopped || link.IsCancellationRequested) { rs.Abort(); return; }
                        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    }
                    finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
                    if (!Unchanged(it)) { await Text(rs, 409, "This file was changed on the laptop while the checksum was calculated."); return; }
                    h = (etag, Convert.ToHexString(sha.Hash!).ToLowerInvariant()); hashes[idx] = h;
                }
                finally { hashSlot.Release(); }
            }
            finally { Leave(ip); }
        }
        await Text(rs, 200, h.Hex + "  " + Path.GetFileName(it.Rel) + "\n");   // the same layout as the sha256sum program
    }

    // ---------- password ----------
    bool HasSession(HttpListenerRequest rq)
    {
        var ck = rq.Cookies["mi_s"]?.Value; if (string.IsNullOrEmpty(ck)) return false;
        lock (sessions) { if (!sessions.TryGetValue(ck, out var last)) return false; long now = Environment.TickCount64; if (now - last > SessionIdleMs) { sessions.Remove(ck); return false; } sessions[ck] = now; return true; }
    }

    async Task Login(HttpListenerRequest rq, HttpListenerResponse rs)
    {
        var ip = ClientIp(rq);
        if (guard.PwLocked(ip, out var wait)) { rs.AddHeader("Retry-After", wait.ToString()); await Text(rs, 429, LoginPage(true, "Too many tries. Wait a minute.", IsHttps(rq)), "text/html"); return; }
        if (rq.ContentLength64 > 2048) { await Text(rs, 413, "Request too large"); return; }   // a password form is tiny
        if (!await loginSlots.WaitAsync(0)) { rs.AddHeader("Retry-After", "2"); await Text(rs, 429, LoginPage(true, "Busy. Try again in a moment.", IsHttps(rq)), "text/html"); return; }
        try
        {
            string body; using (var r = new StreamReader(rq.InputStream, Encoding.UTF8, false, 1024, true)) { var buf = new char[1024]; int n = await r.ReadAsync(buf, 0, buf.Length); body = new string(buf, 0, n); }
            string pw = "";
            foreach (var kv in body.Split('&')) { var p = kv.Split('=', 2); if (p.Length == 2 && p[0] == "p") pw = Uri.UnescapeDataString(p[1].Replace('+', ' ')); }
            if (pw.Length > 128) pw = pw[..128];   // the owner's password is at most 64 characters
            var want = pwHash;
            if (want != null && CryptographicOperations.FixedTimeEquals(HashPassword(pw), want))
            {
                guard.PwOk(ip);
                var sid = Base64Url(RandomNumberGenerator.GetBytes(24));
                lock (sessions) { while (sessions.Count >= 200) sessions.Remove(sessions.MinBy(x => x.Value).Key); sessions[sid] = Environment.TickCount64; }
                rs.AddHeader("Set-Cookie", $"mi_s={sid}; Path=/s/{Token}; HttpOnly; SameSite=Strict" + (LocalMode && !IsHttps(rq) ? "" : "; Secure"));   // a Secure cookie is never kept by a browser on plain http, so the local link (http) sets it without Secure; the global link is https
                await Text(rs, 200, UnlockedPage(IsHttps(rq)), "text/html"); return;   // the padlock opens for a moment, then the page goes on to the files (meta refresh, no script)
            }
            guard.PwFail(ip);
            await Task.Delay(800);
            await Text(rs, 401, LoginPage(true, "Wrong password.", IsHttps(rq)), "text/html");
        }
        finally { loginSlots.Release(); }
    }

    // ---------- one file (resumable) ----------
    async Task File1(HttpListenerRequest rq, HttpListenerResponse rs, int idx, CancellationToken link)
    {
        var it = Items[idx]; var fi = new FileInfo(it.Path);
        if (!fi.Exists) { await Text(rs, 404, "This file is gone from the laptop."); return; }
        if (!Unchanged(it)) { await Text(rs, 409, "This file was changed on the laptop after sharing started, so it is not sent. Ask the owner to share it again."); return; }
        long len = fi.Length, start = 0, end = len - 1; bool partial = false;
        string etag = $"\"{len:x}-{fi.LastWriteTimeUtc.Ticks:x}\"";
        var rh = rq.Headers["Range"]; var ifr = rq.Headers["If-Range"];
        if (rh != null && (ifr == null || ifr == etag))
        {
            if (!HttpRange.TryParse(rh, len, out start, out end)) { rs.AddHeader("Content-Range", $"bytes */{len}"); await Text(rs, 416, "Bad range"); return; }
            partial = true;
        }
        if (rq.HttpMethod == "HEAD")   // only asks for the size: no download entry, so no "Finished" row appears
        {
            rs.StatusCode = partial ? 206 : 200; rs.ContentType = "application/octet-stream";
            rs.AddHeader("Accept-Ranges", "bytes"); rs.AddHeader("ETag", etag);
            if (partial) rs.AddHeader("Content-Range", $"bytes {start}-{end}/{len}");
            rs.ContentLength64 = end - start + 1; rs.Close(); return;
        }
        var ip = ClientIp(rq);
        if (!await TryEnter(rs, ip)) return;
        bool changed = false;
        var d = new ShareDl { Id = Interlocked.Increment(ref dlId), Name = it.Rel, Ip = ip, Total = end - start + 1, ToEnd = end >= len - 1 };
        dls[d.Id] = d;
        using var revoked = link.Register(() => { try { rs.Abort(); } catch { } });
        try
        {
            rs.StatusCode = partial ? 206 : 200; rs.ContentType = "application/octet-stream";
            rs.AddHeader("Accept-Ranges", "bytes"); rs.AddHeader("ETag", etag);
            rs.AddHeader("Content-Disposition", "attachment; filename*=UTF-8''" + Uri.EscapeDataString(Path.GetFileName(it.Rel)));
            if (partial) rs.AddHeader("Content-Range", $"bytes {start}-{end}/{len}");
            rs.ContentLength64 = end - start + 1;
            using var fs = new FileStream(fi.FullName, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 0, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });   // BufferSize 0: we read blocks of 256 KB ourselves
            fs.Seek(start, SeekOrigin.Begin);
            // a visitor who stops reading (but does not close the connection) must not keep one of the 8 download places forever: 2 minutes without progress ends it
            using var idle = new CancellationTokenSource(); idle.CancelAfter(TimeSpan.FromMinutes(2));
            using var idleReg = idle.Token.Register(() => { try { rs.Abort(); } catch { } });
            const int Blk = 1 << 18;
            var cur = System.Buffers.ArrayPool<byte>.Shared.Rent(Blk); var oth = System.Buffers.ArrayPool<byte>.Shared.Rent(Blk);   // two pooled blocks: the next one is read from the disk while this one is sent
            long left = d.Total;
            Task<int> rd = left > 0 ? fs.ReadAsync(cur.AsMemory(0, (int)Math.Min(Blk, left))).AsTask() : Task.FromResult(0);
            try
            {
                while (left > 0 && !stopped && !link.IsCancellationRequested)
                {
                    int n = await rd;
                    if (n <= 0) break;
                    long after = left - n;
                    rd = after > 0 ? fs.ReadAsync(oth.AsMemory(0, (int)Math.Min(Blk, after))).AsTask() : Task.FromResult(0);
                    await rs.OutputStream.WriteAsync(cur.AsMemory(0, n)); left = after; d.Sent += n;
                    idle.CancelAfter(TimeSpan.FromMinutes(2));
                    (cur, oth) = (oth, cur);
                }
            }
            finally
            {
                try { await rd; } catch { }   // neither the file nor the blocks are released while a read is still running
                System.Buffers.ArrayPool<byte>.Shared.Return(cur); System.Buffers.ArrayPool<byte>.Shared.Return(oth);
            }
            changed = left == 0 && !Unchanged(it);   // the bytes went out, but the file changed while it was read: not counted as a good download
            d.Done = left == 0 && !changed; d.Failed = !d.Done;
            if (changed) d.Note = "File changed while it was sent";
            rs.Close();
        }
        catch { d.Failed = !d.Done; try { rs.Abort(); } catch { } }   // the visitor closed the tab or lost the connection: they can resume with Range
        finally { Leave(ip); Prune(); if (!changed && (d.Sent > 0 || len == 0)) MarkSent(idx, start, d.Sent, len); }
    }

    // ---------- all files as one streamed ZIP (no temp file; the visitor starts again if it breaks) ----------
    async Task Zip(HttpListenerRequest rq, HttpListenerResponse rs, CancellationToken link)
    {
        if (rq.HttpMethod == "HEAD") { await Text(rs, 200, ""); return; }
        var ip = ClientIp(rq);
        if (!await TryEnter(rs, ip)) return;
        var d = new ShareDl { Id = Interlocked.Increment(ref dlId), Name = "All files (ZIP)", Ip = ip, Total = Items.Sum(i => i.Size), ToEnd = true };
        dls[d.Id] = d;
        using var revoked = link.Register(() => { try { rs.Abort(); } catch { } });
        // a visitor who stops reading must not keep a download place forever: 2 minutes without progress ends it (the same rule as a single file)
        using var idle = new CancellationTokenSource(); idle.CancelAfter(TimeSpan.FromMinutes(2));
        using var idleReg = idle.Token.Register(() => { try { rs.Abort(); } catch { } });
        var good = new List<int>(); bool problem = false, finished = false;
        try
        {
            rs.StatusCode = 200; rs.ContentType = "application/zip"; rs.SendChunked = true;
            rs.AddHeader("Content-Disposition", "attachment; filename=\"MoveIt-files.zip\"");
            using (var zip = new ZipArchive(rs.OutputStream, ZipArchiveMode.Create, true))
            {
                var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 18);
                try
                {
                    for (int i = 0; i < Items.Count; i++)
                    {
                        var it = Items[i];
                        if (stopped || link.IsCancellationRequested) break;
                        if (!Unchanged(it)) { problem = true; continue; }   // missing or changed since sharing started: left out, and the owner sees that the ZIP is not complete
                        var entry = zip.CreateEntry(SafeEntry(it.Rel), CompressionLevel.NoCompression);   // stored, not compressed: fastest, and most big files are already compressed
                        try { if (it.Modified > 0) { var w = new DateTime(it.Modified, DateTimeKind.Utc); if (w.Year >= 1980 && w.Year <= 2107) entry.LastWriteTime = new DateTimeOffset(w); } } catch { }
                        using var es = entry.Open();
                        using var fs = new FileStream(it.Path, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 0, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });
                        long sent = 0; int n;
                        while (!stopped && !link.IsCancellationRequested && (n = await fs.ReadAsync(buf.AsMemory(0, 1 << 18))) > 0)
                        { await es.WriteAsync(buf.AsMemory(0, n)); d.Sent += n; sent += n; idle.CancelAfter(TimeSpan.FromMinutes(2)); }
                        if (stopped || link.IsCancellationRequested) break;
                        if ((it.Modified == 0 || sent == it.Size) && Unchanged(it)) good.Add(i); else problem = true;
                    }
                    finished = !stopped && !link.IsCancellationRequested;
                }
                finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
            }
            d.Done = finished && !problem; d.Failed = !d.Done;
            if (finished && problem) d.Note = "Some files were missing or changed and are not complete in the ZIP";
            rs.Close();
            if (finished) foreach (var i in good) MarkSent(i, 0, Items[i].Size, Items[i].Size);   // only files that were sent completely and unchanged count
        }
        catch { d.Failed = !d.Done; try { rs.Abort(); } catch { } }
        finally { Leave(ip); Prune(); }
    }

    static string SafeEntry(string rel)
    {
        var parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "." && p != ".." && !p.Contains(':')).ToArray();
        return parts.Length == 0 ? "file" : string.Join("/", parts);
    }

    // ---------- thumbnails (images only, made by us with BitmapDecoder, kept in memory) ----------
    // Two sizes: /t/<i> = small (192 px, <= 256 KB, for the 56 px tiles), /t/<i>?s=l = large (800 px, <= 400 KB, for the big preview). Any other ?s= value is refused.
    // We do NOT rely on the Windows shell thumbnail: it can return another type or a big PNG and then the page showed a broken picture.
    // The picture is decoded, scaled, flattened on white (JPEG has no transparency), turned upright by its EXIF tag and saved as JPEG.
    // If decoding fails and the original file is small, the original is sent. If nothing works the answer is 404 and the page just shows the type badge behind it.
    sealed class ThumbData { public byte[] Data = Array.Empty<byte>(); public string Type = ""; public long Tick; }
    readonly ConcurrentDictionary<int, ThumbData> thumbs = new();   // key = index * 2 + (large ? 1 : 0)
    readonly SemaphoreSlim thumbSlots = new(2);
    const int SmallPx = 192, LargePx = 800, SmallMaxBytes = 256 * 1024, LargeMaxBytes = 400 * 1024;
    const long ThumbSourceMax = 80L * 1024 * 1024;
    static readonly HashSet<string> ThumbExt = new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "png", "gif", "webp", "bmp", "heic", "heif" };
    static bool HasThumb(string rel) => ThumbExt.Contains(Ext(rel));

    async Task Thumb(HttpListenerRequest rq, HttpListenerResponse rs, int idx)
    {
        var it = Items[idx];
        var sz = rq.QueryString["s"];
        if (!HasThumb(it.Rel) || !Unchanged(it) || (sz != null && sz != "s" && sz != "l")) { await Text(rs, 404, "Not found"); return; }
        bool large = sz == "l"; int key = idx * 2 + (large ? 1 : 0);
        if (!thumbs.TryGetValue(key, out var t) || (t.Data.Length == 0 && Environment.TickCount64 - t.Tick > 30000))   // a failure is remembered for 30 s only
        {
            await thumbSlots.WaitAsync();
            try { t = await MakeThumb(it.Path, large); } finally { thumbSlots.Release(); }
            if (thumbs.Count > 300) thumbs.Clear();   // keeps memory small on a share with thousands of pictures
            thumbs[key] = t;
        }
        if (t.Data.Length == 0) { await Text(rs, 404, "Not found"); return; }
        try
        {
            rs.StatusCode = 200; rs.ContentType = t.Type; rs.ContentLength64 = t.Data.Length;
            if (rq.HttpMethod != "HEAD") await rs.OutputStream.WriteAsync(t.Data);
            rs.Close();
        }
        catch { try { rs.Abort(); } catch { } }
    }

    static async Task<ThumbData> MakeThumb(string path, bool large)
    {
        var r = new ThumbData { Tick = Environment.TickCount64 };
        int cap = large ? LargeMaxBytes : SmallMaxBytes, px = large ? LargePx : SmallPx;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0 || fi.Length > ThumbSourceMax) return r;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
                using var ras = fs.AsRandomAccessStream();
                var dec = await BitmapDecoder.CreateAsync(ras);
                uint w0 = dec.PixelWidth, h0 = dec.PixelHeight;
                if (w0 == 0 || h0 == 0) throw new InvalidDataException("empty picture");
                double sc = Math.Min(1.0, (double)px / Math.Max(w0, h0));   // never enlarge
                uint sw = Math.Max(1u, (uint)Math.Round(w0 * sc)), sh = Math.Max(1u, (uint)Math.Round(h0 * sc));
                var tr = new BitmapTransform { ScaledWidth = sw, ScaledHeight = sh, InterpolationMode = BitmapInterpolationMode.Fant };
                var pd = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, tr, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                var pix = pd.DetachPixelData();
                for (int i = 0; i + 3 < pix.Length; i += 4)   // flatten transparency on white
                {
                    int a = pix[i + 3]; if (a == 255) continue;
                    pix[i] = (byte)((pix[i] * a + 255 * (255 - a)) / 255); pix[i + 1] = (byte)((pix[i + 1] * a + 255 * (255 - a)) / 255); pix[i + 2] = (byte)((pix[i + 2] * a + 255 * (255 - a)) / 255); pix[i + 3] = 255;
                }
                int w = (int)sw, h = (int)sh, o = await ReadOrientation(dec);
                if (o == 3 || o == 6 || o == 8) pix = Rotate(pix, ref w, ref h, o);
                foreach (var q in new[] { 0.80f, 0.65f, 0.50f, 0.35f })
                {
                    var jpg = await EncodeJpeg(pix, (uint)w, (uint)h, q);
                    if (jpg.Length > 0 && jpg.Length <= cap) { r.Data = jpg; r.Type = "image/jpeg"; return r; }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("MakeThumb decode failed: " + ex.Message); }
            // fallback: the original file, only when it is already small and a type every browser knows
            if (fi.Length <= cap)
            {
                string type = Ext(path) switch { "jpg" or "jpeg" => "image/jpeg", "png" => "image/png", "gif" => "image/gif", "webp" => "image/webp", "bmp" => "image/bmp", _ => "" };
                if (type.Length > 0) { r.Data = await File.ReadAllBytesAsync(path); r.Type = type; }
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("MakeThumb failed: " + ex.Message); r.Data = Array.Empty<byte>(); }
        return r;
    }

    static async Task<int> ReadOrientation(BitmapDecoder dec)
    {
        try
        {
            var p = await dec.BitmapProperties.GetPropertiesAsync(new[] { "System.Photo.Orientation" });
            if (p.TryGetValue("System.Photo.Orientation", out var v) && v.Value is ushort o) return o;
        }
        catch { }
        return 1;
    }

    // turn a Bgra8 picture by 180 (3), 90 clockwise (6) or 90 counter-clockwise (8); w and h become the new size
    static byte[] Rotate(byte[] s, ref int w, ref int h, int o)
    {
        int nw = o == 3 ? w : h, nh = o == 3 ? h : w; var d = new byte[s.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int dx = o == 3 ? w - 1 - x : o == 6 ? h - 1 - y : y;
                int dy = o == 3 ? h - 1 - y : o == 6 ? x : w - 1 - x;
                Buffer.BlockCopy(s, (y * w + x) * 4, d, (dy * nw + dx) * 4, 4);
            }
        w = nw; h = nh; return d;
    }

    static async Task<byte[]> EncodeJpeg(byte[] bgra, uint w, uint h, float quality)
    {
        using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var props = new BitmapPropertySet();
        props.Add("ImageQuality", new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single));
        var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, ms, props);
        enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, bgra);
        await enc.FlushAsync();
        ms.Seek(0);
        using var rd = ms.AsStreamForRead(); using var mo = new MemoryStream();
        await rd.CopyToAsync(mo);
        return mo.ToArray();
    }

    // ---------- the link people open ----------
    // Windows gives a random address like https://shuttle-understood-bottom-verification.trycloudflare.com/s/<token>/ (no custom domain without an account).
    // The app shows and shares a MOVE IT address instead: <site>get/#<base64url(host)>.<token>. Everything after # never leaves the browser (the website's server never sees it);
    // website/public/get/index.html checks the host (only *.trycloudflare.com or *.lhr.life) and then opens the real link.
    public const string Site = "https://aryangupta-builds.github.io/Move-it/";
    public static volatile bool Branding = true;   // Settings > General > MOVE IT branding: off = no "Sent with Move It" footer on the download page

    public static string DirectLink(string tunnelUrl, string token) => tunnelUrl.TrimEnd('/') + "/s/" + token + "/";

    public static string BrandedLink(string tunnelUrl, string token)
    {
        try
        {
            var u = new Uri(tunnelUrl); var h = u.Host.ToLowerInvariant();
            if (u.Scheme != "https" || !h.EndsWith(".trycloudflare.com")) return DirectLink(tunnelUrl, token);
            return Site + "get/#" + Base64Url(Encoding.UTF8.GetBytes(h)) + "." + token;
        }
        catch { return DirectLink(tunnelUrl, token); }
    }

    // ---------- the short link (Cloudflare Worker, see moveit-link-worker.js) ----------
    // <worker>/<tunnel-name>/<token>  ->  the Worker opens https://<tunnel-name>.trycloudflare.com/s/<token>/ for the visitor.
    // With PROXY = true in the Worker the visitor only ever sees the Worker address. Empty Worker address = the old Move It link (BrandedLink).
    public const string DefaultWorker = "https://cold-king-5e4f.moveitwindows.workers.dev";
    // the previous default; settings that still hold exactly this address are moved to DefaultWorker once when settings are loaded (any other address the person typed is kept)
    public const string LegacyWorker = "https://young-art-3fe2.rr-surprise.workers.dev";

    // "" when the text is empty or not a plain https address; otherwise https://host (no path, no slash at the end)
    public static string NormalizeWorker(string? text)
    {
        var s = (text ?? "").Trim();
        if (s.Length == 0) return "";
        if (!s.Contains("://")) s = "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host.Length == 0 || !u.Host.Contains('.')) return "";
        return "https://" + u.Authority;
    }

    public static string ShortLink(string? worker, string tunnelUrl, string token)
    {
        var w = NormalizeWorker(worker);
        if (w.Length == 0) return BrandedLink(tunnelUrl, token);
        try
        {
            var h = new Uri(tunnelUrl).Host.ToLowerInvariant();
            const string suffix = ".trycloudflare.com";
            if (h.EndsWith(suffix))
            {
                var name = h.Substring(0, h.Length - suffix.Length);
                if (name.Length > 0 && !name.Contains('.')) return w + "/" + name + "/" + token;
            }
        }
        catch { }
        return BrandedLink(tunnelUrl, token);
    }

    // ---------- the web pages (same HTML and CSS as ShareLink.kt; light + dark by the visitor's setting, no scripts, logo and icons are inline) ----------
    const string LogoUri = "data:image/png;base64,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";
    const string Css = ":root{color-scheme:light dark;--f:Geist,Inter,system-ui,-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;--bg:#f5f6fa;--card:#fff;--line:#e4e7ee;--ink:#0e1016;--dim:#5d6473;--acc:#2563eb;--accT:#fff;--wa:rgba(37,99,235,.20);--wb:rgba(124,58,237,.15);--err:#dc2626;--sh:0 1px 2px rgba(16,24,40,.04),0 8px 28px rgba(16,24,40,.06)}@media(prefers-color-scheme:dark){:root{--bg:#09090b;--card:#141418;--line:#26262d;--ink:#f4f4f6;--dim:#9a9aa6;--acc:#4f8dff;--accT:#08101f;--wa:rgba(79,141,255,.24);--wb:rgba(139,92,246,.20);--err:#f87171;--sh:0 1px 2px rgba(0,0,0,.3),0 12px 36px rgba(0,0,0,.35)}}*{box-sizing:border-box}html{-webkit-text-size-adjust:100%}body{margin:0;min-height:100vh;display:flex;justify-content:center;padding:26px 16px 40px;color:var(--ink);font:15px/1.5 var(--f);-webkit-font-smoothing:antialiased;background:radial-gradient(60% 50% at 18% 0,var(--wa),transparent 70%),radial-gradient(55% 50% at 85% 0,var(--wb),transparent 70%),var(--bg);background-repeat:no-repeat}main{width:100%;max-width:640px}.top{display:flex;align-items:center;gap:10px;margin-bottom:26px}.top img{width:36px;height:36px;border-radius:10px}.top b{font-size:15px;font-weight:700;letter-spacing:.14em}.top span{margin-left:auto;font-size:12px;color:var(--dim);background:var(--card);border:1px solid var(--line);border-radius:999px;padding:4px 12px}h1{margin:0 0 8px;font-size:clamp(26px,6vw,34px);line-height:1.15;font-weight:650;letter-spacing:-.03em;overflow-wrap:anywhere}.meta{display:flex;flex-wrap:wrap;gap:4px 18px;margin:0 0 22px;color:var(--dim);font-size:14px}.meta b{color:var(--ink);font-weight:600}.card{background:var(--card);border:1px solid var(--line);border-radius:24px;box-shadow:var(--sh);padding:6px 18px}.row{display:flex;align-items:center;gap:14px;padding:13px 0;border-bottom:1px solid var(--line)}.row:last-child{border-bottom:0}.ic,.pv{position:relative;display:grid;place-items:center;overflow:hidden;background:var(--cs);color:var(--c);font:700 11px/1 ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;letter-spacing:.04em}.ic{flex:none;width:56px;height:56px;border-radius:14px}.ic i,.pv i{font-style:normal}.ic u,.pv u{position:absolute;inset:0;background-position:center;background-size:cover;background-repeat:no-repeat;text-decoration:none}.pv{width:100%;aspect-ratio:16/10;max-height:320px;margin:14px 0 0;border-radius:18px;font-size:13px}.fx{border-bottom:1px solid var(--line)}.fx:last-child{border-bottom:0}.fx .row{border-bottom:0;padding:12px 0 14px}.k-img{--c:#3b82f6;--cs:rgba(59,130,246,.15)}.k-vid{--c:#8b5cf6;--cs:rgba(139,92,246,.15)}.k-aud{--c:#f43f5e;--cs:rgba(244,63,94,.14)}.k-doc{--c:#d97706;--cs:rgba(217,119,6,.15)}.k-zip{--c:#16a34a;--cs:rgba(22,163,74,.15)}.k-oth{--c:#64748b;--cs:rgba(100,116,139,.16)}.nm{flex:1;min-width:0}.nm b{display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-size:14px;font-weight:600}.nm small{color:var(--dim);font-size:12px}a.b,button.b{display:inline-flex;align-items:center;justify-content:center;min-height:42px;padding:0 20px;border:0;border-radius:20px;background:var(--acc);color:var(--accT);font:600 14px/1 var(--f);text-decoration:none;cursor:pointer;white-space:nowrap}a.b:hover,button.b:hover{filter:brightness(1.08)}a.b.o{background:transparent;color:var(--ink);border:1px solid var(--line)}.all{display:flex;flex-wrap:wrap;align-items:center;gap:12px;margin-top:16px}.hint{color:var(--dim);font-size:12px}.pw{padding:26px 22px}.pw svg{display:block;width:44px;height:44px;margin-bottom:12px;color:var(--acc)}.pw h2{margin:0 0 4px;font-size:20px;font-weight:650;letter-spacing:-.02em}.pw p{margin:0 0 16px;color:var(--dim);font-size:14px}label{display:block;color:var(--dim);font-size:13px;font-weight:600}input{width:100%;margin:8px 0 14px;padding:12px 14px;border:1px solid var(--line);border-radius:14px;background:var(--bg);color:var(--ink);font:16px var(--f)}input:focus{outline:2px solid var(--acc);outline-offset:1px}.pw p.e{margin:12px 0 0;color:var(--err);font-size:13px}footer{margin-top:26px;color:var(--dim);font-size:12px;text-align:center}footer a{color:var(--acc);font-weight:600;text-decoration:none}@media(max-width:420px){.row{gap:11px}.ic{width:48px;height:48px}a.b{padding:0 14px;min-height:38px}}";
    const string Css2 = ".nm small a{color:var(--acc);font-weight:600;text-decoration:none}.bar{display:none;height:6px;margin-top:7px;border-radius:99px;background:var(--line);overflow:hidden}.bar i{display:block;height:100%;width:0;background:var(--acc);border-radius:99px;transition:width .4s}.ps{display:none;margin-top:3px;color:var(--dim);font-size:12px}.seq .bar,.seq .ps{display:block}.ok,.no,.rt{display:none;flex:none}.ok,.no{width:28px;height:28px}.seq .row a.b{display:none}.row.r{box-shadow:inset 3px 0 0 var(--acc);padding-left:10px}.row.d .bar i{background:#16a34a}.row.d .ok{display:block}.row.d .ps{color:#16a34a}.row.x .bar i{background:var(--err)}.row.x .ps{color:var(--err)}.row.x .no{display:block}.row.x .rt{display:inline-flex}.row.d .ok path{stroke-dasharray:1;stroke-dashoffset:1;animation:dr .5s .05s ease forwards}@keyframes dr{to{stroke-dashoffset:0}}button.b.o{background:transparent;color:var(--ink);border:1px solid var(--line)}button.b:disabled{opacity:.6;cursor:default}button.b.rt{min-height:34px;padding:0 14px}.pw .lk{display:block;width:72px;height:72px;margin:0 auto;color:var(--acc);overflow:visible}.lkw{position:relative;width:72px;margin:0 auto 14px}.lk .sh{transform-origin:32px 22px}.lk.sk{animation:shk .5s}@keyframes shk{20%,60%{transform:translateX(-6px)}40%,80%{transform:translateX(6px)}100%{transform:none}}.lk.op .sh{transform:translate(0,-5px) rotate(24deg);animation:lift .7s .2s cubic-bezier(.3,1.5,.5,1) backwards}@keyframes lift{from{transform:none}}.lkw .rg{position:absolute;inset:-6px;border-radius:50%;border:2px solid var(--acc);opacity:0;animation:rg 1s .55s ease-out}@keyframes rg{0%{transform:scale(.7);opacity:.7}100%{transform:scale(1.5);opacity:0}}.pw.un{text-align:center}.pw.un h2{animation:fi .4s .5s backwards}@keyframes fi{from{opacity:0}}@media(prefers-reduced-motion:reduce){*{animation:none!important;transition:none!important}.row.d .ok path{stroke-dashoffset:0}}";
    const string SeqJs = """
(function(){
var b=document.getElementById('seq');if(!b)return;
var rows=document.querySelectorAll('.row[data-i]'),n=rows.length,base=[],cur=-1,busy=false,single=false,t0=0,fs=0,hint=document.getElementById('seqh');
var label=b.textContent;
function fmt(x){if(x<1024)return x+' B';var u=['KB','MB','GB','TB'],i=-1;do{x/=1024;i++}while(x>=1024&&i<3);return x.toFixed(x<10?1:0)+' '+u[i]}
function st(i,c,t,p){var r=rows[i];r.classList.remove('w','r','d','x');r.classList.add(c);r.querySelector('.ps').textContent=t;r.querySelector('.bar i').style.width=p+'%'}
function get(i,ok,no){fetch('st?i='+i,{credentials:'same-origin',cache:'no-store'}).then(function(r){if(!r.ok)throw 0;return r.json()}).then(ok,no)}
function fin(){busy=false;single=false;b.disabled=false;b.textContent=label;var x=document.querySelectorAll('.row.x').length;hint.textContent=x?'Finished. '+x+' file(s) need another try.':'All files finished.'}
function next(){if(single||cur+1>=n){fin();return}go(cur+1)}
function go(i){get(i,function(e){base[i]=e.id;cur=i;t0=Date.now();fs=0;st(i,'r','Starting...',0);
try{rows[i].scrollIntoView({block:'nearest',behavior:'smooth'})}catch(z){}
var a=document.createElement('a');a.href='f/'+i;a.download='';a.style.display='none';document.body.appendChild(a);a.click();a.remove();tick()},
function(){hint.textContent='Could not reach the sender. Reload the page and try again.';fin()})}
function tick(){setTimeout(function(){get(cur,function(e){var i=cur;
if(e.id>base[i]){var p=e.t?Math.min(100,Math.floor(e.s*100/e.t)):0;
if(e.d){st(i,'d','Done - '+fmt(e.t),100);next();return}
if(e.f){if(!fs)fs=Date.now();if(Date.now()-fs>4000){st(i,'x','Stopped. You can try this file again.',p);next();return}}else{fs=0}
st(i,'r',fmt(e.s)+' of '+fmt(e.t)+' ('+p+'%)',p)}
else if(Date.now()-t0>20000){st(i,'x','Did not start. Your browser may have blocked it.',0);next();return}
tick()},function(){tick()})},500)}
b.onclick=function(){if(busy)return;busy=true;single=false;b.disabled=true;document.body.classList.add('seq');
for(var i=0;i<n;i++)st(i,'w','Waiting',0);go(0)};
[].forEach.call(document.querySelectorAll('.rt'),function(btn){btn.onclick=function(){if(busy)return;
var i=+btn.closest('.row').getAttribute('data-i');busy=true;single=true;b.disabled=true;document.body.classList.add('seq');st(i,'w','Waiting',0);go(i)}});
})();
""";
    const string LockSvg = "<svg viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round' aria-hidden='true'><rect x='4' y='10.5' width='16' height='10' rx='3'/><path d='M8 10.5V8a4 4 0 0 1 8 0v2.5'/></svg>";
    const string OffSvg = "<svg viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='1.8' stroke-linecap='round' aria-hidden='true'><circle cx='12' cy='12' r='9'/><path d='M5.6 5.6l12.8 12.8'/></svg>";

    static string Esc(string s) => WebUtility.HtmlEncode(s);

    static string Ext(string name) => Path.GetExtension(name).TrimStart('.').ToLowerInvariant();

    static string Kind(string name)
    {
        switch (Ext(name))
        {
            case "jpg": case "jpeg": case "png": case "gif": case "webp": case "bmp": case "heic": case "heif": case "avif": case "svg": case "tif": case "tiff": return "img";
            case "mp4": case "mov": case "mkv": case "avi": case "webm": case "m4v": case "wmv": case "3gp": return "vid";
            case "mp3": case "wav": case "flac": case "m4a": case "aac": case "ogg": case "opus": return "aud";
            case "pdf": case "doc": case "docx": case "xls": case "xlsx": case "ppt": case "pptx": case "txt": case "rtf": case "csv": case "odt": case "md": return "doc";
            case "zip": case "rar": case "7z": case "tar": case "gz": case "iso": return "zip";
            default: return "oth";
        }
    }

    static string Badge(string name) { var e = Ext(name).ToUpperInvariant(); return e.Length == 0 ? "FILE" : e.Length > 4 ? e[..4] : e; }

    static string Lock(string cls) =>
        "<svg class='lk " + cls + "' viewBox='0 0 48 48' fill=none stroke=currentColor stroke-width=2.6 stroke-linecap=round stroke-linejoin=round aria-hidden=true><g class=sh><path d='M16 22v-6a8 8 0 0 1 16 0v6' /></g><rect x=10 y=22 width=28 height=20 rx=5 /><circle cx=24 cy=32 r=2.2 fill=currentColor stroke=none /></svg>";

    static string Head(string title, string extraHead = "") =>
        "<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><meta name=robots content=noindex><meta name=color-scheme content='light dark'>" + extraHead + "<title>" + Esc(title) + "</title><style>" + Css + Css2 +
        "</style><body><main><div class=top><img src='" + LogoUri + "' alt='Move It'><b>Move It</b><span>Private link</span></div>";

    static string Foot(string note, string extra = "") =>
        "<footer>" + (note.Length == 0 ? "" : "<p>" + note + "</p>") + (Branding ? "<a href='" + Site + "' rel='noopener noreferrer'>Sent with Move It · get the app</a>" : "") + "</footer>" + extra + "</main></body></html>";

    string Left()
    {
        var t = ExpiresUtc - DateTime.UtcNow; if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} d {t.Hours} h";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes} min";
        return $"{Math.Max(1, (int)Math.Ceiling(t.TotalMinutes))} min";
    }

    string Page(string? nonce)
    {
        long total = Items.Sum(i => i.Size);
        var sb = new StringBuilder(Head("Files from " + deviceName));
        sb.Append("<h1>Files from ").Append(Esc(deviceName)).Append("</h1><p class=meta><span><b>").Append(Items.Count).Append("</b> ").Append(Items.Count == 1 ? "file" : "files")
          .Append("</span><span><b>").Append(AppInfo.Fmt(total)).Append("</b> in total</span><span>Link stops in <b>").Append(Left()).Append("</b></span></p>");
        if (StopWhenDone) sb.Append("<p class=meta><span>This link turns off after all files are downloaded</span></p>");
        sb.Append("<div class=card>");
        bool bigPreview = Items.Count <= 3;   // 1 to 3 files: a big picture on top; 4 or more: small tiles in the rows
        for (int i = 0; i < Items.Count; i++)
        {
            var it = Items[i]; bool th = HasThumb(it.Rel), big = th && bigPreview;
            // The picture is a CSS background on a layer ABOVE the type badge. If the picture cannot be made, the layer stays empty and the badge shows: no broken-image icon, no script.
            if (big) sb.Append("<div class=fx><div class='pv k-").Append(Kind(it.Rel)).Append("'><i>").Append(Esc(Badge(it.Rel))).Append("</i><u style=\"background-image:url('t/").Append(i).Append("?s=l')\"></u></div>");
            sb.Append("<div class=row data-i=").Append(i).Append('>');
            if (!big)
            {
                sb.Append("<span class='ic k-").Append(Kind(it.Rel)).Append("'><i>").Append(Esc(Badge(it.Rel))).Append("</i>");
                if (th) sb.Append("<u style=\"background-image:url('t/").Append(i).Append("')\"></u>");
                sb.Append("</span>");
            }
            sb.Append("<span class=nm><b title='").Append(Esc(it.Rel)).Append("'>").Append(Esc(it.Rel)).Append("</b><small>").Append(AppInfo.Fmt(it.Size))
              .Append(" · <a href='h/").Append(i).Append("'>SHA-256</a></small><span class=bar><i></i></span><span class=ps></span></span><svg class=ok viewBox='0 0 24 24' fill=none stroke='#16a34a' stroke-width=2.2 stroke-linecap=round stroke-linejoin=round aria-hidden=true><circle cx=12 cy=12 r=10 opacity=.3 /><path d='M7 12.5l3.2 3.2L17 9' pathLength=1 /></svg><svg class=no viewBox='0 0 24 24' fill=none stroke='#dc2626' stroke-width=2.2 stroke-linecap=round aria-hidden=true><circle cx=12 cy=12 r=10 opacity=.3 /><path d='M8.5 8.5l7 7M15.5 8.5l-7 7' /></svg><button type=button class='b o rt'>Try again</button><a class=b href='f/").Append(i).Append("'>Download</a></div>");
            if (big) sb.Append("</div>");
        }
        sb.Append("</div>");
        if (Items.Count > 1) sb.Append("<div class=all><a class='b o' href='zip'>Download all as ZIP</a><span class=hint>One file, made while it downloads. If it breaks, start it again.</span></div>");
        if (nonce != null) sb.Append("<div class=all><button class='b o' id=seq type=button>Download all files one by one</button><span class=hint id=seqh aria-live=polite>Starts each file after the previous one finished. If your browser asks, choose Allow.</span></div>");
        sb.Append(Foot(LocalMode ? "These files come straight from that laptop over your local network. This connection is not encrypted (HTTP)." : "These files come straight from that laptop, so speed depends on its internet.", nonce == null ? "" : "<script nonce='" + nonce + "'>" + SeqJs + "</script>"));
        return sb.ToString();
    }

    string LoginPage(bool wrong, string msg = "", bool https = false)
    {
        var sb = new StringBuilder(Head("Password needed"));
        sb.Append("<div class='card pw'><div class=lkw>").Append(Lock(wrong ? "sk" : "")).Append("</div><h2>Password needed</h2><p>The sender protected these files. Type the password to open them.</p>")
          .Append("<form method=post action='login'><label>Password<input type=password name=p autofocus autocomplete=off></label><button class=b type=submit>Open files</button>");
        if (wrong) sb.Append("<p class=e>").Append(Esc(msg)).Append("</p>");
        sb.Append("</form>");
        if (https) sb.Append("<p class=hint>Connection is encrypted (HTTPS)</p>");
        else if (LocalMode) sb.Append("<p class=hint>Local network link. This connection is not encrypted (HTTP).</p>");
        sb.Append("</div>").Append(Foot(""));
        return sb.ToString();
    }

    string UnlockedPage(bool https)
    {
        var sb = new StringBuilder(Head("Unlocked", "<meta http-equiv=refresh content='1.4;url=/s/" + Token + "/'>"));
        sb.Append("<div class='card pw un'><div class=lkw>").Append(Lock("op")).Append("<span class=rg></span></div><h2>Unlocked</h2><p>Opening the files...</p><a class=b href='/s/").Append(Token).Append("/'>Continue</a>");
        if (https) sb.Append("<p class=hint>Connection is encrypted (HTTPS)</p>");
        else if (LocalMode) sb.Append("<p class=hint>Local network link. This connection is not encrypted (HTTP).</p>");
        sb.Append("</div>").Append(Foot(""));
        return sb.ToString();
    }

    // shown for every visit after the link is finished, also after a refresh: the Move It logo (in the header of Head) and the one line
    static string ExpiredPage() =>
        Head("Link expired") + "<div class='card pw'>" + OffSvg + "<h2>This link has been expired</h2><p>Ask the sender to share a new link.</p></div>" + Foot("");
}
