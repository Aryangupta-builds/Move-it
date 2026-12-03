using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MoveIt;

// SEND > "Share with a link". This laptop is the server. Files are streamed straight from disk; nothing is uploaded anywhere.
// The server listens on 127.0.0.1 only (nobody on the Wi-Fi can reach it). QuickTunnel.cs (cloudflared) forwards the public https address to it.
// Rules: long random token in the path, link expires, Stop() kills it at once, optional password, ONLY the chosen files are served
// (files are addressed by number, never by path, so ../ tricks have nothing to work with), Range requests (resume) for single files, streamed ZIP for "all".
// Written, NOT compiled, NOT tested over a real tunnel.
public sealed class ShareItem
{
    public string Path = "", Rel = ""; public long Size;
}

public sealed class ShareDl
{
    public int Id; public string Name = "", Ip = ""; public long Sent, Total; public bool Done, Failed; public DateTime Started = DateTime.UtcNow;
}

public sealed class LinkShare
{
    public const int MaxFiles = 20000;
    public string Token { get; } = Base64Url(RandomNumberGenerator.GetBytes(32));   // 256 bits
    public int Port { get; private set; }
    public DateTime ExpiresUtc { get; }
    public IReadOnlyList<ShareItem> Items { get; }
    public bool Stopped => stopped;
    public Action? Ended;   // raised once: Stop() or expiry

    readonly string deviceName;
    readonly byte[]? pwHash;
    readonly HashSet<string> sessions = new();
    readonly ConcurrentDictionary<int, ShareDl> dls = new();
    readonly SemaphoreSlim slots = new(8);
    HttpListener? l;
    Timer? expiry;
    volatile bool stopped;
    int dlId, fails; long lockedUntil;

    public LinkShare(IEnumerable<ShareItem> items, string deviceName, string password, TimeSpan life)
    {
        Items = items.ToList(); this.deviceName = deviceName;
        pwHash = string.IsNullOrEmpty(password) ? null : SHA256.HashData(Encoding.UTF8.GetBytes(password));
        ExpiresUtc = DateTime.UtcNow + life;
    }

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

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
                if (File.Exists(p)) { var fi = new FileInfo(p); list.Add(new ShareItem { Path = fi.FullName, Rel = Unique(fi.Name), Size = fi.Length }); }
                else if (Directory.Exists(p))
                {
                    var root = new DirectoryInfo(p);
                    var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (var f in root.EnumerateFiles("*", opt))
                    {
                        if (list.Count >= MaxFiles) break;
                        list.Add(new ShareItem { Path = f.FullName, Rel = Unique(Path.Combine(root.Name, Path.GetRelativePath(root.FullName, f.FullName))), Size = f.Length });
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
        var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); Port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        l = new HttpListener(); l.Prefixes.Add($"http://127.0.0.1:{Port}/"); l.Start();   // a loopback prefix needs no administrator rights
        _ = Task.Run(Loop);
        var left = ExpiresUtc - DateTime.UtcNow; if (left < TimeSpan.FromSeconds(1)) left = TimeSpan.FromSeconds(1);
        expiry = new Timer(_ => Stop(), null, left, Timeout.InfiniteTimeSpan);
    }

    public void Stop()
    {
        if (stopped) return; stopped = true;
        try { expiry?.Dispose(); } catch { }
        try { l?.Abort(); } catch { }   // Abort (not Stop) also drops the connections that are still downloading
        lock (sessions) sessions.Clear();
        try { Ended?.Invoke(); } catch { }
    }

    public List<ShareDl> Downloads() => dls.Values.OrderByDescending(d => d.Started).Take(12).ToList();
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
        rs.AddHeader("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'");
    }

    bool TokenOk(string t) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(t), Encoding.UTF8.GetBytes(Token));

    string ClientIp(HttpListenerRequest rq) => rq.Headers["CF-Connecting-IP"] ?? rq.RemoteEndPoint?.Address.ToString() ?? "";

    async Task Handle(HttpListenerContext c)
    {
        var rq = c.Request; var rs = c.Response;
        try
        {
            Harden(rs);
            if (stopped || DateTime.UtcNow >= ExpiresUtc) { await Text(rs, 404, "Not found"); return; }   // a dead link looks like any wrong address
            // https only: if the tunnel says the visitor came in over plain http, send them to https
            var proto = rq.Headers["X-Forwarded-Proto"];
            if (proto != null && proto.Equals("http", StringComparison.OrdinalIgnoreCase) && rq.Headers["Host"] is string host && rq.RawUrl != null)
            { rs.StatusCode = 308; rs.AddHeader("Location", "https://" + host + rq.RawUrl); rs.Close(); return; }

            var segs = (rq.Url?.AbsolutePath ?? "/").Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length < 2 || segs[0] != "s" || !TokenOk(segs[1])) { await Text(rs, 404, "Not found"); return; }
            string rest = segs.Length > 2 ? segs[2] : "";
            bool get = rq.HttpMethod == "GET" || rq.HttpMethod == "HEAD";

            if (rest == "login" && rq.HttpMethod == "POST" && pwHash != null) { await Login(rq, rs); return; }
            if (!get) { await Text(rs, 405, "Not allowed"); return; }
            if (pwHash != null && !HasSession(rq)) { await Text(rs, 200, LoginPage(false), "text/html"); return; }

            if (rest == "") { await Text(rs, 200, Page(), "text/html"); return; }
            if (rest == "f" && segs.Length == 4 && int.TryParse(segs[3], out var idx) && idx >= 0 && idx < Items.Count) { await File1(rq, rs, idx); return; }
            if (rest == "zip" && segs.Length == 3) { await Zip(rq, rs); return; }
            await Text(rs, 404, "Not found");
        }
        catch { try { rs.Abort(); } catch { } }
    }

    // ---------- password ----------
    bool HasSession(HttpListenerRequest rq)
    {
        var ck = rq.Cookies["mi_s"]?.Value; if (string.IsNullOrEmpty(ck)) return false;
        lock (sessions) return sessions.Contains(ck);
    }

    async Task Login(HttpListenerRequest rq, HttpListenerResponse rs)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref lockedUntil)) { await Text(rs, 429, LoginPage(true, "Too many tries. Wait a minute."), "text/html"); return; }
        string body; using (var r = new StreamReader(rq.InputStream, Encoding.UTF8, false, 1024, true)) { var buf = new char[512]; int n = await r.ReadAsync(buf, 0, buf.Length); body = new string(buf, 0, n); }
        string pw = "";
        foreach (var kv in body.Split('&')) { var p = kv.Split('=', 2); if (p.Length == 2 && p[0] == "p") pw = Uri.UnescapeDataString(p[1].Replace('+', ' ')); }
        if (CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(pw)), pwHash!))
        {
            Interlocked.Exchange(ref fails, 0);
            var sid = Base64Url(RandomNumberGenerator.GetBytes(24));
            lock (sessions) { if (sessions.Count > 200) sessions.Clear(); sessions.Add(sid); }
            rs.AddHeader("Set-Cookie", $"mi_s={sid}; Path=/s/{Token}; HttpOnly; Secure; SameSite=Strict");
            rs.StatusCode = 303; rs.AddHeader("Location", $"/s/{Token}/"); rs.Close(); return;
        }
        if (Interlocked.Increment(ref fails) >= 8) { Interlocked.Exchange(ref fails, 0); Interlocked.Exchange(ref lockedUntil, Environment.TickCount64 + 60000); }
        await Task.Delay(800);
        await Text(rs, 401, LoginPage(true, "Wrong password."), "text/html");
    }

    // ---------- one file (resumable) ----------
    async Task File1(HttpListenerRequest rq, HttpListenerResponse rs, int idx)
    {
        var it = Items[idx]; var fi = new FileInfo(it.Path);
        if (!fi.Exists) { await Text(rs, 404, "This file is gone from the laptop."); return; }
        long len = fi.Length, start = 0, end = len - 1; bool partial = false;
        string etag = $"\"{len:x}-{fi.LastWriteTimeUtc.Ticks:x}\"";
        var rh = rq.Headers["Range"]; var ifr = rq.Headers["If-Range"];
        if (rh != null && (ifr == null || ifr == etag))
        {
            if (!rh.StartsWith("bytes=") || rh.Contains(',')) { await Text(rs, 416, "Bad range"); return; }
            var p = rh[6..].Split('-', 2);
            bool okA = long.TryParse(p[0], out var a);
            bool okB = long.TryParse(p.Length > 1 ? p[1] : "", out var b);
            if (!okA && okB) { start = Math.Max(0, len - b); end = len - 1; }   // "-N" = the last N bytes
            else if (okA) { start = a; end = okB ? Math.Min(b, len - 1) : len - 1; }
            else { await Text(rs, 416, "Bad range"); return; }
            if (start >= len || start > end) { rs.AddHeader("Content-Range", $"bytes */{len}"); await Text(rs, 416, "Bad range"); return; }
            partial = true;
        }
        if (!await slots.WaitAsync(0)) { await Text(rs, 503, "Too many downloads at once. Try again in a moment."); return; }
        var d = new ShareDl { Id = Interlocked.Increment(ref dlId), Name = it.Rel, Ip = ClientIp(rq), Total = end - start + 1 };
        dls[d.Id] = d;
        try
        {
            rs.StatusCode = partial ? 206 : 200; rs.ContentType = "application/octet-stream";
            rs.AddHeader("Accept-Ranges", "bytes"); rs.AddHeader("ETag", etag);
            rs.AddHeader("Content-Disposition", "attachment; filename*=UTF-8''" + Uri.EscapeDataString(Path.GetFileName(it.Rel)));
            if (partial) rs.AddHeader("Content-Range", $"bytes {start}-{end}/{len}");
            rs.ContentLength64 = end - start + 1;
            if (rq.HttpMethod == "HEAD") { rs.Close(); d.Done = true; return; }
            using var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 18, true);
            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[1 << 18]; long left = d.Total;
            while (left > 0 && !stopped)
            {
                int n = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)));
                if (n <= 0) break;
                await rs.OutputStream.WriteAsync(buf.AsMemory(0, n)); left -= n; d.Sent += n;
            }
            d.Done = left == 0; d.Failed = left != 0;
            rs.Close();
        }
        catch { d.Failed = !d.Done; try { rs.Abort(); } catch { } }   // the visitor closed the tab or lost the connection: they can resume with Range
        finally { slots.Release(); }
    }

    // ---------- all files as one streamed ZIP (no temp file; the visitor starts again if it breaks) ----------
    async Task Zip(HttpListenerRequest rq, HttpListenerResponse rs)
    {
        if (rq.HttpMethod == "HEAD") { await Text(rs, 200, ""); return; }
        if (!await slots.WaitAsync(0)) { await Text(rs, 503, "Too many downloads at once. Try again in a moment."); return; }
        var d = new ShareDl { Id = Interlocked.Increment(ref dlId), Name = "All files (ZIP)", Ip = ClientIp(rq), Total = Items.Sum(i => i.Size) };
        dls[d.Id] = d;
        try
        {
            rs.StatusCode = 200; rs.ContentType = "application/zip"; rs.SendChunked = true;
            rs.AddHeader("Content-Disposition", "attachment; filename=\"MoveIt-files.zip\"");
            using (var zip = new ZipArchive(rs.OutputStream, ZipArchiveMode.Create, true))
            {
                var buf = new byte[1 << 18];
                foreach (var it in Items)
                {
                    if (stopped) break;
                    if (!File.Exists(it.Path)) continue;
                    var entry = zip.CreateEntry(SafeEntry(it.Rel), CompressionLevel.NoCompression);   // stored, not compressed: fastest, and most big files are already compressed
                    using var es = entry.Open();
                    using var fs = new FileStream(it.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 18, true);
                    int n; while ((n = await fs.ReadAsync(buf)) > 0) { await es.WriteAsync(buf.AsMemory(0, n)); d.Sent += n; }
                }
            }
            d.Done = !stopped; d.Failed = stopped;
            rs.Close();
        }
        catch { d.Failed = !d.Done; try { rs.Abort(); } catch { } }
        finally { slots.Release(); }
    }

    static string SafeEntry(string rel)
    {
        var parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "." && p != ".." && !p.Contains(':')).ToArray();
        return parts.Length == 0 ? "file" : string.Join("/", parts);
    }

    // ---------- the web page (same look as the Windows app: dark #101114 background, #1C1E23 cards, #3E91FF accent, Segoe UI, 24 px cards) ----------
    const string Css = @"
:root{color-scheme:dark light;--bg:#101114;--card:#1c1e23;--line:#2a2d34;--text:#f3f4f6;--dim:#9aa0ab;--acc:#3e91ff;--accT:#0b1220}
@media (prefers-color-scheme:light){:root{--bg:#f3f5f9;--card:#fff;--line:#e4e8ef;--text:#14161a;--dim:#5b6270;--acc:#1a73e8;--accT:#fff}}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font-family:'Segoe UI Variable','Segoe UI',system-ui,sans-serif;min-height:100vh;display:flex;justify-content:center;padding:28px 16px}
main{width:100%;max-width:640px}h1{font-size:28px;font-weight:600;margin:0 0 4px}p.s{color:var(--dim);margin:0 0 22px;font-size:14px}
.card{background:var(--card);border:1px solid var(--line);border-radius:24px;padding:8px 22px}
.row{display:flex;align-items:center;gap:14px;padding:14px 0;border-bottom:1px solid var(--line)}.row:last-child{border-bottom:0}
.n{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-weight:600;font-size:14px}.z{color:var(--dim);font-size:12px;white-space:nowrap}
a.b,button.b{display:inline-block;background:var(--acc);color:var(--accT);border:0;border-radius:20px;min-height:40px;padding:9px 20px;font:600 14px 'Segoe UI Variable','Segoe UI',system-ui,sans-serif;text-decoration:none;cursor:pointer}
a.b.o{background:transparent;color:var(--text);border:1px solid var(--line)}.all{margin-top:18px;display:flex;gap:12px;align-items:center;flex-wrap:wrap}
input{width:100%;padding:11px 14px;border-radius:14px;border:1px solid var(--line);background:var(--bg);color:var(--text);font-size:15px;margin:8px 0 14px}.e{color:#ef4444;font-size:13px;margin:6px 0 0}
footer{color:var(--dim);font-size:12px;margin-top:22px}";

    string Page()
    {
        var sb = new StringBuilder();
        long total = Items.Sum(i => i.Size);
        sb.Append("<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><meta name=robots content=noindex><title>Files from ").Append(WebUtility.HtmlEncode(deviceName)).Append("</title><style>").Append(Css).Append("</style><main>");
        sb.Append("<h1>Files from ").Append(WebUtility.HtmlEncode(deviceName)).Append("</h1><p class=s>").Append(Items.Count).Append(Items.Count == 1 ? " file, " : " files, ").Append(AppInfo.Fmt(total)).Append(". They come straight from that laptop, so speed depends on its internet.</p><div class=card>");
        for (int i = 0; i < Items.Count; i++)
        {
            var it = Items[i];
            sb.Append("<div class=row><span class=n title='").Append(WebUtility.HtmlEncode(it.Rel)).Append("'>").Append(WebUtility.HtmlEncode(it.Rel)).Append("</span><span class=z>").Append(AppInfo.Fmt(it.Size))
              .Append("</span><a class=b href='f/").Append(i).Append("'>Download</a></div>");
        }
        sb.Append("</div>");
        if (Items.Count > 1) sb.Append("<div class=all><a class='b o' href='zip'>Download all as ZIP</a><span class=z>One file, made while it downloads. If it breaks, start it again.</span></div>");
        sb.Append("<footer>Sent with MOVE IT. This link stops working when the sender stops sharing.</footer></main></html>");
        return sb.ToString();
    }

    string LoginPage(bool wrong, string msg = "")
    {
        return "<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><meta name=robots content=noindex><title>Password needed</title><style>" + Css + "</style><main>" +
               "<h1>Password needed</h1><p class=s>The sender protected these files.</p><div class=card style='padding:22px'><form method=post action='login'><label>Password<input type=password name=p autofocus autocomplete=off></label><button class=b type=submit>Open</button>" +
               (wrong ? "<p class=e>" + WebUtility.HtmlEncode(msg) + "</p>" : "") + "</form></div></main></html>";
    }
}
