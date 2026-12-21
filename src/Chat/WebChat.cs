using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// A small chat page for browsers on this network. Memory only, 5 minute life, random link.
// The Windows app reads and writes the same list (Snapshot / PostFromApp), so the laptop can chat too.
static class WebChat
{
    const int MaxBody = 16000, MaxName = 30, MaxText = 2000;
    static readonly TimeSpan Life = TimeSpan.FromMinutes(5), Alive = TimeSpan.FromSeconds(12);   // a device counts as connected while its page keeps asking (every 2 s)
    internal const string AppCid = "app";   // sender id of the laptop's own messages; a browser can never use it
    static readonly object gate = new();
    static TcpListener? server;
    static string url = "";
    static readonly List<(string from, string text, DateTime at, string cid)> msgs = new();   // also guards seen and version
    static readonly Dictionary<string, DateTime> seen = new();   // other devices (by address) and when their page last asked
    static int version;
    static readonly HashSet<string> own = new(); static DateTime ownAt;   // this laptop's own addresses (cached for 10 s)
    public static bool Running => server != null;
    public static string Url { get { lock (gate) return url.Length == 0 ? "" : url + "#k=" + Convert.ToHexString(key); } }   // the part after # is never sent over the network

    // ---------- encryption: the key travels only in the link / QR code. Blob = iv(16) | data XOR HMAC-SHA256 counter stream | HMAC tag(32) ----------
    static byte[] key = RandomNumberGenerator.GetBytes(32);
    static readonly HashSet<string> used = new();   // request ivs already seen: a recorded request cannot be sent again
    // Only a holder of the key can add to this set (the tag is checked first) and it is emptied on every Start / Stop, but it is still capped. It is NOT
    // purged by age: the sealed bodies carry no timestamp, so forgetting an iv after Life would let a recorded request be sent again. At the cap, new sealed requests are refused.
    const int MaxUsed = 50_000;

    static byte[] Mix(byte[] iv, byte[] data)
    {
        using var h = new HMACSHA256(HMACSHA256.HashData(key, "enc"u8.ToArray()));
        var input = new byte[20]; iv.CopyTo(input, 0);
        var o = new byte[data.Length];
        for (int i = 0, n = 0; i < data.Length; i += 32, n++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(input.AsSpan(16), n);
            var block = h.ComputeHash(input);
            for (int j = 0; j < 32 && i + j < data.Length; j++) o[i + j] = (byte)(data[i + j] ^ block[j]);
        }
        return o;
    }

    static byte[] Tag(string label, byte[] head) =>
        HMACSHA256.HashData(HMACSHA256.HashData(key, "mac"u8.ToArray()), Encoding.UTF8.GetBytes(label).Concat(head).ToArray());

    internal static byte[] Seal(string label, byte[] plain)
    {
        var iv = RandomNumberGenerator.GetBytes(16);
        var head = iv.Concat(Mix(iv, plain)).ToArray();
        return head.Concat(Tag(label, head)).ToArray();
    }

    internal static byte[]? Open(string label, byte[] blob, bool once = true)
    {
        if (blob.Length < 48) return null;
        var head = blob[..^32];
        if (!CryptographicOperations.FixedTimeEquals(Tag(label, head), blob[^32..])) return null;
        if (once) lock (used) { if (used.Count >= MaxUsed || !used.Add(Convert.ToHexString(head, 0, 16))) return null; }
        return Mix(head[..16], head[16..]);
    }

    /// one message for the Windows screen
    public readonly record struct Msg(string From, string Text, DateTime At, bool FromApp);

    /// changes every time the list changes (new message, expiry, stop): the screen redraws only when it differs
    public static int Version { get { lock (msgs) { Prune(); return version; } } }

    /// other devices whose page asked in the last 12 seconds. This laptop's own browser (loopback or its own address) never counts.
    public static int RemoteDevices { get { lock (msgs) { var now = DateTime.UtcNow; return seen.Count(k => now - k.Value < Alive); } } }

    public static List<Msg> Snapshot() { lock (msgs) { Prune(); return msgs.Select(m => new Msg(m.from, m.text, m.at, m.cid == AppCid)).ToList(); } }

    /// the laptop answers from inside the app; false when Web Chat is stopped or the text is empty
    // ---------- files: memory only, same 5 minute life as messages ----------
    internal const int MaxFile = 10 << 20, MaxFiles = 50 << 20;
    internal const char FileMark = '\u0001';   // a file message is FileMark + id + ":" + name
    static readonly Dictionary<string, (string name, byte[] data, DateTime at)> files = new();

    static string? Keep(string name, byte[] data)
    {
        name = Cut(string.Concat(Path.GetFileName(name).Where(ch => !char.IsControl(ch) && ch != '"')), 120);
        if (name.Length == 0) name = "file";
        lock (msgs)
        {
            Prune();
            if (data.Length == 0 || data.Length > MaxFile || files.Values.Sum(f => (long)f.data.Length) + data.Length > MaxFiles) return null;
            var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            files[id] = (name, data, DateTime.UtcNow);
            return FileMark + id + ":" + name;
        }
    }

    public static bool PostFile(string name, byte[] data) => Running && Keep(name, data) is { } mark && PostFromApp(mark);

    public static byte[]? FileData(string id) { lock (msgs) { Prune(); return files.TryGetValue(id, out var f) ? f.data : null; } }

    // the laptop's own random name for this chat run (nobody is asked for a name)
    public static string HostName { get; private set; } = "Host";
    internal static string Anon()
    {
        string[] a = { "Swift", "Quiet", "Brave", "Calm", "Lucky", "Sunny", "Misty", "Clever", "Gentle", "Bold" }, b = { "Otter", "Falcon", "Panda", "Fox", "Heron", "Koala", "Lynx", "Robin", "Tiger", "Whale" };
        return a[RandomNumberGenerator.GetInt32(10)] + " " + b[RandomNumberGenerator.GetInt32(10)] + " " + (10 + RandomNumberGenerator.GetInt32(90));
    }

    public static bool PostFromApp(string text)
    {
        if (!Running) return false;
        text = Cut(text, MaxText);
        if (text.Length == 0) return false;
        lock (msgs) { Prune(); Add(HostName, text, AppCid); }
        return true;
    }

    // callers hold lock (msgs)
    static void Prune() { foreach (var k in files.Where(f => DateTime.UtcNow - f.Value.at > Life).Select(f => f.Key).ToList()) files.Remove(k); if (msgs.RemoveAll(m => DateTime.UtcNow - m.at > Life) > 0) version++; }
    static void Add(string name, string text, string cid)
    {
        msgs.Add((name.Length == 0 ? "Guest" : name, text, DateTime.UtcNow, cid));
        if (msgs.Count > 200) msgs.RemoveAt(0);
        version++;
    }
    static string Json() => JsonSerializer.Serialize(msgs.Select(m => new object[] { m.from, m.text, new DateTimeOffset(DateTime.SpecifyKind(m.at, DateTimeKind.Utc)).ToUnixTimeMilliseconds(), m.cid }));

    static IPAddress Norm(IPAddress a) { if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4(); return a.AddressFamily == AddressFamily.InterNetworkV6 ? new IPAddress(a.GetAddressBytes()) : a; }

    // true for this laptop itself: loopback or any address of one of its own network adapters
    static bool IsOwn(IPAddress a)
    {
        a = Norm(a);
        if (IPAddress.IsLoopback(a)) return true;
        lock (own)
        {
            if (DateTime.UtcNow - ownAt > TimeSpan.FromSeconds(10))
            {
                own.Clear();
                try { foreach (var n in NetworkInterface.GetAllNetworkInterfaces()) foreach (var u in n.GetIPProperties().UnicastAddresses) own.Add(Norm(u.Address).ToString()); } catch { }
                ownAt = DateTime.UtcNow;
            }
            return own.Contains(a.ToString());
        }
    }

    static void Touch(string cid) { if (cid.Length == 0) return; lock (msgs) { seen[cid] = DateTime.UtcNow; if (!numbers.ContainsKey(cid)) numbers[cid] = numbers.Count + 1; } }
    static readonly Dictionary<string, int> numbers = new();
    public static string DeviceNumbers { get { lock (msgs) { var now = DateTime.UtcNow; return string.Join(", ", seen.Where(k => now - k.Value < Alive).Select(k => "#" + numbers[k.Key])); } } }

    // Global: a second listener on 127.0.0.1 only, which the cloudflared tunnel forwards to
    static TcpListener? loop; static QuickTunnel? tunnel; static string publicUrl = "";
    public static bool GlobalWanted { get { lock (gate) return tunnel != null; } }
    public static string GlobalUrl { get { lock (gate) return publicUrl.Length == 0 || server == null ? "" : publicUrl + new Uri(url).AbsolutePath + "#k=" + Convert.ToHexString(key); } }
    static string asker = "", globalFail = ""; static bool denied;
    public static string Asker { get { lock (gate) return asker; } }
    public static string GlobalFail { get { lock (gate) return globalFail; } }
    public static string GlobalState => GlobalWanted ? (GlobalUrl.Length > 0 ? "ready" : "starting") : Asker.Length > 0 ? "asked" : denied ? "denied" : GlobalFail.Length > 0 ? "failed" : "";
    public static void Answer(bool allow)
    {
        lock (gate) { asker = ""; denied = !allow; }
        if (allow && !StartGlobal()) lock (gate) globalFail = "The internet helper could not start.";
    }
    static string GlobalHeaders()
    {
        var state = GlobalState; var info = state == "ready" ? GlobalUrl.Split('#')[0] : GlobalFail;
        return "X-Global: " + state + "\r\n" + (info.Length > 0 && Seal("g>", Encoding.UTF8.GetBytes(info)) is { } box ? "X-Global-Info: " + Convert.ToBase64String(box) + "\r\n" : "");
    }
    public static bool StartGlobal()
    {
        lock (gate)
        {
            if (server == null || tunnel != null || !QuickTunnel.Available) return false;
            asker = ""; globalFail = ""; denied = false;
            var owner = server; var token = new Uri(url).AbsolutePath.Trim('/');
            var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); loop = l;
            _ = Task.Run(() => AcceptLoop(l, c => Serve(c, token, owner, true), "internet"));
            var t = new QuickTunnel();
            t.Ready = u => { lock (gate) if (tunnel == t) publicUrl = u; };
            t.Failed = why => { lock (gate) if (tunnel == t) { globalFail = why; t.Dispose(); l.Stop(); tunnel = null; publicUrl = ""; } };
            tunnel = t;
            if (t.Start(((IPEndPoint)l.LocalEndpoint).Port)) return true;
            l.Stop(); tunnel = null; return false;
        }
    }

    // Accepts connections until the listener is stopped (the normal end). Anything else is written to the start-up trace instead of vanishing.
    static async Task AcceptLoop(TcpListener l, Func<TcpClient, Task> serve, string what)
    {
        try { while (true) { var c = await l.AcceptTcpClientAsync(); _ = Watch(serve(c), what); } }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
        catch (Exception e) { Boot.Write("WebChat (" + what + ") stopped accepting: " + e.Message); }
    }
    static async Task Watch(Task t, string what) { try { await t; } catch (Exception e) { Boot.Write("WebChat (" + what + ") request failed: " + e.Message); } }

    // the page sends a random 8-32 hex id so it can tell its own messages from the others; anything else is ignored
    static string CleanCid(string v) { v = v.Trim(); return v.Length is >= 8 and <= 32 && v.All(Uri.IsHexDigit) ? v.ToLowerInvariant() : ""; }

    public static string Start(IPAddress? bind = null)   // bind: only the self-test passes loopback
    {
        lock (gate)
        {
            if (server != null) return url;   // already running: never leave a second listener behind
            var ip = bind ?? NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork && Local(a.Address))?.Address
                ?? throw new Exception("Join a local network first.");
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var s = new TcpListener(ip, 0);
            s.Start();
            lock (msgs) { msgs.Clear(); seen.Clear(); files.Clear(); used.Clear(); version++; }   // a new run starts empty
            key = RandomNumberGenerator.GetBytes(32);
            HostName = Anon();
            server = s;
            url = $"http://{ip}:{((IPEndPoint)s.LocalEndpoint).Port}/{token}";
            _ = Task.Run(() => AcceptLoop(s, c => Serve(c, token, s), "local"));
            return url;
        }
    }

    /// Stop: the chat is wiped and the app says "stopped" at once. The old listener stays up for 6 more seconds and answers every request with the
    /// "temporary chat has ended" page (410), so a browser that is still open says so instead of showing a plain connection error.
    public static void Stop()
    {
        TcpListener? old;
        TcpListener? oldLoop; QuickTunnel? oldTunnel;
        lock (gate) { old = server; server = null; url = ""; oldLoop = loop; loop = null; asker = ""; globalFail = ""; denied = false; oldTunnel = tunnel; tunnel = null; publicUrl = ""; }
        lock (msgs) { msgs.Clear(); seen.Clear(); numbers.Clear(); files.Clear(); used.Clear(); version++; }
        if (old != null) _ = Task.Run(async () => { try { await Task.Delay(6000); } catch { } try { old.Stop(); oldLoop?.Stop(); oldTunnel?.Dispose(); } catch { } });
    }

    // loopback, private LAN and link-local only (the same visitors the Android page lets in)
    internal static bool Local(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily != AddressFamily.InterNetwork) return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal;
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    static string Cut(string s, int max)
    {
        s = s.Trim();
        if (s.Length <= max) return s;
        return s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)];
    }

    static async Task Serve(TcpClient c, string token, TcpListener owner, bool viaTunnel = false)
    {
        using (c)
        try
        {
            if (c.Client.RemoteEndPoint is not IPEndPoint from || !Local(from.Address)) return;
            using var limit = new CancellationTokenSource(5000);
            var st = c.GetStream();
            async Task Send(string status, string type, string text)
            {
                var data = Encoding.UTF8.GetBytes(text);
                await st.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}; charset=utf-8\r\nContent-Length: {data.Length}\r\nCache-Control: no-store\r\n{GlobalHeaders()}Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Now: {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}\r\nConnection: close\r\n\r\n"), limit.Token);
                await st.WriteAsync(data, limit.Token);
            }
            async Task Refuse(string status)
            {
                if (status.StartsWith("404")) await Send(status, "text/html", BrandPages.NotFound()); else await Send(status, "text/plain", status[4..]);
                c.Client.Shutdown(SocketShutdown.Send);   // read what is still coming, or the browser gets a reset instead of the answer
                var rest = new byte[4096]; int total = 0, r;
                while (total < 1 << 20 && (r = await st.ReadAsync(rest, limit.Token)) > 0) total += r;
            }

            var buf = new byte[8192 + MaxBody]; int n = 0, end = -1, len = 0;
            string[] first = Array.Empty<string>();
            string cid = "";
            while (end < 0 || n < end + len)
            {
                int r = await st.ReadAsync(buf.AsMemory(n), limit.Token);
                if (r == 0) return;
                n += r;
                if (end >= 0) continue;
                int at = buf.AsSpan(0, n).IndexOf("\r\n\r\n"u8);
                if (at < 0) { if (n >= 8192) { await Refuse("413 Payload Too Large"); return; } continue; }
                end = at + 4;
                if (end > 8192) { await Refuse("413 Payload Too Large"); return; }
                var lines = Encoding.ASCII.GetString(buf, 0, at).Split("\r\n");
                first = lines[0].Split(' ');
                var ch = lines.FirstOrDefault(x => x.StartsWith("X-Cid:", StringComparison.OrdinalIgnoreCase));
                if (ch != null) cid = CleanCid(ch[6..]);
                if (first.Length >= 2 && first[0] == "POST" && first[1] == "/" + token + "/f")
                {
                    var nh = lines.FirstOrDefault(x => x.StartsWith("X-Name:", StringComparison.OrdinalIgnoreCase));
                    var lh = lines.FirstOrDefault(x => x.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    if (!ReferenceEquals(server, owner) || lh == null || !int.TryParse(lh[15..].Trim(), out var size) || size <= 0 || size > MaxFile + 48) { await Refuse("413 Payload Too Large"); return; }
                    var body = new byte[size];
                    int got = Math.Min(n - end, size);
                    Array.Copy(buf, end, body, 0, got);
                    using var slow = new CancellationTokenSource(60_000);
                    while (got < size) { int x = await st.ReadAsync(body.AsMemory(got), slow.Token); if (x == 0) return; got += x; }
                    byte[]? plain = Open("f>", body), nameBytes = null;
                    try { nameBytes = Open("n>", Convert.FromBase64String(nh?[7..].Trim() ?? "")); } catch (FormatException) { }   // sender and file name are ONE sealed, use-once header: "from\nfile name"
                    var np = nameBytes == null ? Array.Empty<string>() : Encoding.UTF8.GetString(nameBytes).Split('\n', 2);
                    if (plain == null || np.Length != 2) { await Send("403 Forbidden", "text/plain", "Wrong key"); return; }
                    var mark = Keep(np[1], plain);
                    if (mark == null || !ReferenceEquals(server, owner)) { await Send("413 Payload Too Large", "text/plain", "No room for this file"); return; }
                    if (viaTunnel || !IsOwn(from.Address)) Touch(cid);
                    lock (msgs) Add(Cut(np[0].Trim().Length > 0 ? np[0].Trim() : "Guest", MaxName), mark, cid);
                    await Send("200 OK", "text/plain", "OK");
                    return;
                }
                var cl = lines.FirstOrDefault(x => x.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                if (cl != null && (!int.TryParse(cl[15..].Trim(), out len) || len < 0)) { await Refuse("400 Bad Request"); return; }
                if (len > MaxBody) { await Refuse("413 Payload Too Large"); return; }
            }

            var page = "/" + token;
            if (first.Length < 2) { await Refuse("400 Bad Request"); return; }
            var (method, path) = (first[0], first[1]);
            if (!ReferenceEquals(server, owner)) { await Send("410 Gone", "text/html", BrandPages.ChatClosed()); return; }   // Web Chat was stopped: say so
            bool other = viaTunnel || !IsOwn(from.Address);   // this laptop's own browser is not "another device"
            if (method == "GET" && path == page) { await Send("200 OK", "text/html", Page); return; }
            if (method == "GET" && path.StartsWith(page + "/f/"))
            {
                var id = path[(page.Length + 3)..];
                var data = FileData(id) is { } raw ? Seal("d>" + id, raw) : null;
                if (data == null) { await Refuse("404 Not Found"); return; }
                using var slow = new CancellationTokenSource(60_000);
                await st.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment\r\nContent-Length: {data.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n"), slow.Token);
                await st.WriteAsync(data, slow.Token);
                return;
            }
            if (method == "GET" && path.StartsWith(page + "/p")) { await Send("200 OK", "text/javascript", ";"); return; }   // "is the global address up?"
            if (method == "POST" && path == page + "/g")
            {
                var who = Open("g>", buf[end..(end + len)]);
                if (who == null) { await Refuse("400 Bad Request"); return; }
                lock (gate) if (tunnel == null) { asker = Cut(Encoding.UTF8.GetString(who), MaxName); denied = false; globalFail = ""; }
                await Send("200 OK", "text/plain", "ok"); return;
            }
            if (path != page + "/m" || (method != "GET" && method != "POST")) { await Refuse("404 Not Found"); return; }
            if (other) Touch(cid);
            string json;
            lock (msgs)
            {
                Prune();
                if (method == "POST")
                {
                    var opened = Open("m>", buf[end..(end + len)]);
                    var p = opened == null ? Array.Empty<string>() : Encoding.UTF8.GetString(opened).Split('\n', 2);
                    var text = p.Length == 2 ? Cut(p[1], MaxText) : "";
                    var name = p.Length == 2 ? Cut(p[0], MaxName) : "";   // a wrong key or a plain body opens to nothing: answered with 400, never a crash
                    if (text.Length == 0) json = "";
                    else { Add(name, text, cid); json = Json(); }
                }
                else json = Json();
            }
            if (json.Length == 0) await Send("400 Bad Request", "text/plain", "Empty message");
            else await Send("200 OK", "text/plain", Convert.ToBase64String(Seal("s>", Encoding.UTF8.GetBytes(json))));
        }
        catch { }
    }

    const string Page = """
<!doctype html><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1,viewport-fit=cover"><meta name=color-scheme content="dark light"><title>Move It Temporary Chat</title>
<style>
*{box-sizing:border-box}
:root{--bg:#101114;--card:#1c1e23;--line:#2a2d34;--field:#23262c;--txt:#f2f4f8;--dim:#9a9ca3;--acc:#3e91ff;--onacc:#0b1220;--mine:#2b6fea;--onmine:#fff;--ok:#10b981;--bad:#ef4444;--warn:#f59e0b;--pad:max(16px,calc((100vw - 760px)/2))}
@media(prefers-color-scheme:light){:root{--bg:#f3f5f9;--card:#fff;--line:#e4e8ef;--field:#f0f2f6;--txt:#1b1b1b;--dim:#626466;--acc:#1a73e8;--onacc:#fff;--mine:#1a73e8}}
html,body{height:100%;margin:0}
body{font-family:"Segoe UI Variable","Segoe UI",system-ui,-apple-system,Roboto,sans-serif;color:var(--txt);background:var(--bg);line-height:1.4;display:flex;flex-direction:column;height:100vh;height:100dvh}
header{flex:none;display:flex;align-items:center;justify-content:space-between;gap:12px;padding:12px var(--pad);padding-top:max(12px,env(safe-area-inset-top));background:var(--card);border-bottom:1px solid var(--line)}
h1{font-size:18px;margin:0;font-weight:600}
#st{display:flex;align-items:center;gap:6px;font-size:13px;color:var(--dim);white-space:nowrap}
#st i{width:9px;height:9px;border-radius:50%;background:var(--warn)}
#st.ok i{background:var(--ok)}#st.bad i{background:var(--bad)}
.lost{flex:none;font-size:13px;padding:8px var(--pad);background:var(--bad);color:#fff}
[hidden]{display:none!important}
#l{flex:1 1 0;min-height:0;overflow-y:auto;padding:12px var(--pad);display:flex;flex-direction:column;gap:10px;-webkit-overflow-scrolling:touch}
.empty{margin:auto;text-align:center;color:var(--dim);padding:24px}
.m{display:flex;flex-direction:column;align-self:flex-start;max-width:min(560px,86%);align-items:flex-start}
.m.me{align-self:flex-end;align-items:flex-end}
.who{font-size:12px;color:var(--dim);margin:0 6px 2px}
.b{background:var(--card);border:1px solid var(--line);border-radius:16px 16px 16px 4px;padding:8px 12px;overflow-wrap:anywhere;white-space:pre-wrap}
.me .b{background:var(--mine);color:var(--onmine);border-color:var(--mine);border-radius:16px 16px 4px 16px}
.send .b{opacity:.6}
.fail .b{background:transparent;border:1px solid var(--bad);color:var(--txt)}
.err{font-size:12px;color:var(--bad);margin:2px 6px}
.brand{display:flex;align-items:center;gap:10px;min-width:0}
.logo{flex:none;width:36px;height:36px;object-fit:contain}
.sub{font-size:12px;color:var(--dim);margin-top:1px}
h1{line-height:1.15}
.side{flex:none;display:flex;flex-direction:column;align-items:flex-end;gap:2px}.side button{font-size:12px;max-width:40vw;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ttl{font-size:11px;color:var(--dim);margin:2px 6px 0;opacity:.85}
.ttl.soon{color:var(--warn)}
.m.fade .b{opacity:.55}
footer{flex:none;display:flex;gap:8px;align-items:flex-end;padding:10px var(--pad);padding-bottom:max(10px,env(safe-area-inset-bottom));background:var(--card);border-top:1px solid var(--line)}
input,textarea,button{font:inherit;font-size:16px;min-height:44px;border-radius:12px;border:1px solid var(--line);padding:0 12px}
input,textarea{background:var(--field);color:var(--txt);min-width:0}
textarea{flex:1 1 auto;resize:none;padding:10px 12px;max-height:120px;line-height:1.3}
button{background:var(--acc);color:var(--onacc);border:0;font-weight:600;cursor:pointer}
button.lnk{background:none;color:var(--acc);min-height:0;padding:0;font-size:inherit;font-weight:500;text-decoration:underline}
:focus-visible{outline:2px solid var(--acc);outline-offset:2px}
.ov{position:fixed;inset:0;background:rgba(0,0,0,.55);display:flex;align-items:center;justify-content:center;padding:16px;z-index:5}
.ov form{background:var(--card);border:1px solid var(--line);border-radius:16px;padding:20px;width:100%;max-width:360px;display:flex;flex-direction:column;gap:12px}
.ov h2{margin:0;font-size:18px}.ov p{margin:0;color:var(--dim);font-size:14px}
#l{gap:3px;background:radial-gradient(color-mix(in srgb,var(--dim) 18%,transparent) 1px,transparent 1.5px) 0 0/22px 22px}
.m{position:relative;margin-top:10px;animation:in .18s ease-out}.m.cont{margin-top:0}.m.cont>.who:first-child{display:none}
.m:not(.me){padding-left:36px}.m:not(.me):not(.cont)::before{content:attr(data-i);position:absolute;left:0;top:0;width:28px;height:28px;border-radius:50%;display:grid;place-items:center;font-size:13px;font-weight:700;color:#fff;background:hsl(var(--h) 55% 45%)}
.b{border-radius:18px;box-shadow:0 1px 2px rgba(0,0,0,.18)}.m:not(.me):not(.cont) .b{border-top-left-radius:4px}.m.me:not(.cont) .b{border-top-right-radius:4px}.me .b{border-radius:18px}
footer textarea{border-radius:24px;padding:11px 18px}footer #a,footer #s{flex:none;width:46px;height:46px;border-radius:50%;padding:0}footer #a{background:var(--field);color:var(--txt)}
footer #s{font-size:0}footer #s::after{content:'\27A4';font-size:20px}
@keyframes in{from{opacity:0;transform:translateY(6px)}}@media(prefers-reduced-motion:reduce){.m{animation:none}}
.m.old{animation:none}
/* Web Chat look: same dark cards as the app */
header{background:var(--bg);border:0;padding-bottom:8px}
.logo{width:44px;height:44px;padding:5px;border-radius:14px;background:var(--card);border:1px solid var(--line)}
h1{font-size:19px}
#st{background:var(--card);border:1px solid var(--line);border-radius:99px;padding:3px 10px}
#l{background:var(--card);margin:0 max(8px,calc((100vw - 776px)/2));padding:14px 12px;border:1px solid var(--line);border-radius:22px}
.b{background:var(--field);border-color:transparent;font-size:15px;padding:9px 13px;box-shadow:none}
.empty{font-size:15px;max-width:300px;line-height:1.6}
.empty::before{content:"\1F4AC";display:block;font-size:44px;margin-bottom:8px}
footer{background:var(--bg);border:0;padding-top:8px}
footer textarea{background:var(--card);border-color:var(--line)}
footer #a{background:var(--card);border:1px solid var(--line)}
.ov{backdrop-filter:blur(6px)}
.ov form{border-radius:24px;padding:24px;text-align:center}
.ov input{text-align:center}
.ov button{border-radius:99px;min-height:48px}
#gs{display:flex;gap:8px;align-items:center;justify-content:center;padding:8px 12px;background:var(--card);font-size:13px}#gs[hidden]{display:none}#gs.go{cursor:pointer;background:var(--acc);color:var(--onacc);font-weight:600}
#gs.spin i{width:14px;height:14px;border-radius:50%;border:2px solid var(--line);border-top-color:#2b7fff;animation:sp .8s linear infinite}@keyframes sp{to{transform:rotate(1turn)}}
/* Task 5: Web Chat polish */
header{padding-top:max(14px,env(safe-area-inset-top))}
#cn{font-size:12px;color:var(--dim);background:var(--card);border:1px solid var(--line);border-radius:99px;padding:3px 10px;text-decoration:none;max-width:40vw;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
#cn b{color:var(--txt);font-weight:600}
.b{font-size:15.5px;line-height:1.45;padding:10px 14px}
.me .b{background:linear-gradient(135deg,var(--mine),color-mix(in srgb,var(--mine) 75%,#7c3aed));box-shadow:0 2px 8px color-mix(in srgb,var(--mine) 35%,transparent)}
.who{font-weight:600;letter-spacing:.2px}
#l{scroll-behavior:smooth}
footer{align-items:center}
footer textarea{transition:border-color .15s,box-shadow .15s}
footer textarea:focus{outline:0;border-color:var(--acc);box-shadow:0 0 0 3px color-mix(in srgb,var(--acc) 25%,transparent)}
footer #s{background:var(--acc);color:var(--onacc);transition:opacity .15s,transform .15s}
footer #s:active,footer #a:active{transform:scale(.92)}
footer #s.idle{opacity:.45}
footer #a{font-size:19px}
.empty{color:var(--dim)}
.b{-webkit-user-select:none;user-select:none;-webkit-touch-callout:none}.url{color:#4ea1ff;text-decoration:underline;word-break:break-all}.me .url{color:#d6ebff}.toast{position:fixed;left:50%;bottom:90px;transform:translateX(-50%);background:#222;color:#fff;padding:8px 16px;border-radius:99px;z-index:99}.b{position:relative}.cp{display:none;position:absolute;top:-12px;right:6px;font:12px sans-serif;padding:3px 10px;border-radius:99px;border:1px solid #555;background:#222;color:#fff;cursor:pointer}@media(hover:hover){.b:hover .cp,.cp:focus{display:block}}
.amenu{position:fixed;left:12px;bottom:80px;display:flex;flex-direction:column;background:#222;border:1px solid #444;border-radius:14px;padding:6px;z-index:98}.amenu button{all:unset;cursor:pointer;color:#fff;padding:12px 28px;font:15px sans-serif}
</style>
<body>
<header><div class=brand><img class=logo alt="Move It" src="data:image/png;base64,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"><div><h1>Move It Temporary Chat</h1><div class=sub>&#128274; End-to-end encrypted</div></div></div><div class=side><div id=st role=status aria-live=polite><i></i><span id=stt>Connecting...</span></div><button class=lnk id=gb type=button hidden>Make global</button><span class=lnk id=cn>You: <b id=me></b></span></div></header>
<div id=gs role=status hidden><i></i><span id=gt></span></div>
<div id=lost class=lost role=alert hidden>Connection lost. Trying again... If this stays, the server has probably been closed on the laptop.</div>
<main id=l aria-live=polite></main>
<footer><button id=a type=button aria-label="Attach a file">&#128206;</button><input id=f type=file hidden onchange="upload(this.files[0]);this.value=''"><textarea id=t rows=1 maxlength=2000 placeholder="Type a message" aria-label=Message></textarea><button id=s class=idle type=button>Send</button></footer>
<div class=ov id=ask hidden><form id=nf><h2>What is your name?</h2><p>Other people in this chat will see it. It is kept in this browser only.</p><input id=n maxlength=30 placeholder="Your name" aria-label="Your name" autocomplete=nickname><button type=submit>Start chatting</button></form></div>
<script>
const $=i=>document.getElementById(i),u=location.pathname+'/m';
let name='',cid='',srv=[],pend=[],fails=0,busy=false,sig='',ok=null,skew=0;const LIFE=300000;
function clk(r){const v=+r.headers.get('X-Now');if(v>0)skew=v-Date.now()}
async function gone(r){if(r.status!==410)return false;clearInterval(tm);clearInterval(tk);try{document.open();document.write(await r.text());document.close()}catch{document.body.textContent='The server has been closed.'}return true}
try{name=(localStorage.getItem('mi_name')||'').slice(0,30);cid=localStorage.getItem('mi_cid')||''}catch{}if(!name)name=anon();try{localStorage.setItem('mi_name',name)}catch{}function anon(){const a=['Swift','Quiet','Brave','Calm','Lucky','Sunny','Misty','Clever','Gentle','Bold'],b=['Otter','Falcon','Panda','Fox','Heron','Koala','Lynx','Robin','Tiger','Whale'],r=n=>crypto.getRandomValues(new Uint32Array(1))[0]%n;return a[r(10)]+' '+b[r(10)]+' '+(10+r(90))}
if(!/^[0-9a-f]{32}$/.test(cid)){const a=new Uint8Array(16);(window.crypto||{getRandomValues:x=>x.forEach((_,i)=>x[i]=Math.random()*256)}).getRandomValues(a);cid=[...a].map(x=>x.toString(16).padStart(2,'0')).join('');try{localStorage.setItem('mi_cid',cid)}catch{}}
// arriving from the Wi-Fi page: keep the same name, device number and unsent text
const hp=new URLSearchParams(location.hash.slice(1));
if(/^[0-9a-f]{32}$/.test(hp.get('c')||'')){cid=hp.get('c');name=(hp.get('n')||name).slice(0,30);try{localStorage.setItem('mi_cid',cid);localStorage.setItem('mi_name',name)}catch{}$('t').value=hp.get('d')||'';history.replaceState(null,'',location.pathname+'#k='+hp.get('k'))}
let gBad=0,gTry=0,gGo=false,gU=null,gAt=0,gbT=null;let gFast=0;
function glob(r){const s=r.headers.get('X-Global')||'',i=r.headers.get('X-Global-Info'),https=location.protocol==='https:';let t='';try{if(i)t=new TextDecoder().decode(unseal('g>',unb64(i)))}catch{}
if(gbT===null)gbT=$('gb').textContent;if(['asked','starting','ready'].includes(s)&&!gU&&!gFast)gFast=setTimeout(()=>{gFast=0;load()},700);if(s!=='ready'){gTry=0;gU=null;gAt=0}else if(!gAt)gAt=Date.now()+6000;
let m={asked:'Waiting for the admin to allow\u2026',starting:'Going global\u2026',ready:'Preparing the global link\u2026 Wi-Fi chat keeps working.',denied:'The admin said no. Chat stays on this Wi-Fi.',failed:'Could not go global. '+t+' Chat stays on this Wi-Fi.'}[s]||'';

if(s==='ready'&&gBad>=8)m='Still trying to reach the global link. Your network may be blocking it. Wi-Fi chat keeps working.';if(https)m='';else if(s==='ready'&&t&&!gU&&Date.now()>=gAt)probe(t);
$('gb').hidden=https||!['','denied','failed'].includes(s);$('gs').hidden=!m;$('gt').textContent=m;$('gs').classList.toggle('spin',s==='asked'||s==='starting'||s==='ready');$('gb').textContent=gU?'Switch to the new URL':gbT;if(gU){$('gb').hidden=false;$('gs').hidden=false;$('gs').classList.remove('spin');$('gs').classList.add('go');$('gt').textContent='This chat has been moved to global. Tap here to switch to the new URL.'}else $('gs').classList.remove('go')}
$('gs').onclick=()=>{if(gU)$('gb').click()};
// move only once the global address really answers, and never in the middle of sending
function probe(t){if(gGo)return;gGo=true;const x=document.createElement('script');x.src=t+'/p?'+Date.now();
x.onload=()=>{gU=t;gGo=false;gBad=0;x.remove();load()};
x.onerror=()=>{gBad++;gAt=Date.now()+3000;gGo=false;x.remove();if(gBad>=3){gU=t;load()}};document.head.append(x)}
$('gb').onclick=async()=>{if(gU){location.replace(gU+'#k='+[...KEY].map(b=>b.toString(16).padStart(2,'0')).join('')+'&c='+cid+'&n='+encodeURIComponent(name)+'&d='+encodeURIComponent($('t').value));return}try{await fetch(location.pathname+'/g',{method:'POST',headers:{'X-Cid':cid},body:seal('g>',te(name||'Guest'))});load()}catch{}};
const fmt=ms=>new Date(ms).toLocaleTimeString([],{hour:'numeric',minute:'2-digit'});
function conn(v){if(v===ok)return;ok=v;const s=$('st');s.className=v?'ok':'bad';$('stt').textContent=v?'Connected':'Connection lost';$('lost').hidden=v}
function el(tag,cls,text){const e=document.createElement(tag);if(cls)e.className=cls;if(text!==undefined)e.textContent=text;return e}
const HK=[],HI=[];for(let p=2;HK.length<64;p++){let d=2;while(d*d<=p&&p%d)d++;if(d*d<=p)continue;if(HI.length<8)HI.push(Math.sqrt(p)%1*4294967296|0);HK.push(Math.cbrt(p)%1*4294967296|0)}
function sha(m){const n=(m.length+72>>6)<<6,b=new Uint8Array(n),v=new DataView(b.buffer),w=new Int32Array(64),h=HI.slice(),R=(x,s)=>x>>>s|x<<32-s;b.set(m);b[m.length]=128;v.setUint32(n-4,m.length*8);
for(let o=0;o<n;o+=64){let[a,c,d,e,f,g,i,j]=h;for(let t=0;t<64;t++){w[t]=t<16?v.getInt32(o+4*t):(R(w[t-2],17)^R(w[t-2],19)^w[t-2]>>>10)+w[t-7]+(R(w[t-15],7)^R(w[t-15],18)^w[t-15]>>>3)+w[t-16];
const x=j+(R(f,6)^R(f,11)^R(f,25))+(f&g^~f&i)+HK[t]+w[t]|0,y=(R(a,2)^R(a,13)^R(a,22))+(a&c^a&d^c&d)|0;j=i;i=g;g=f;f=e+x|0;e=d;d=c;c=a;a=x+y|0}
[a,c,d,e,f,g,i,j].forEach((x,k)=>h[k]=h[k]+x|0)}
const r=new Uint8Array(32),q=new DataView(r.buffer);h.forEach((x,k)=>q.setInt32(4*k,x));return r}
const te=s=>new TextEncoder().encode(s),cat=(...a)=>{const r=new Uint8Array(a.reduce((n,x)=>n+x.length,0));let o=0;for(const x of a){r.set(x,o);o+=x.length}return r};
function hmac(k,m){const i=new Uint8Array(64).fill(54),o=new Uint8Array(64).fill(92);k.forEach((x,n)=>{i[n]^=x;o[n]^=x});return sha(cat(o,sha(cat(i,m))))}
const KEY=Uint8Array.from((location.hash.match(/^#k=([0-9A-F]{64})$/i)?.[1]||'').match(/../g)||[],x=>parseInt(x,16)),EK=hmac(KEY,te('enc')),MK=hmac(KEY,te('mac'));
function mix(iv,d){const r=new Uint8Array(d.length),c=cat(iv,new Uint8Array(4)),v=new DataView(c.buffer);for(let i=0,n=0;i<d.length;i+=32,n++){v.setInt32(16,n);const b=hmac(EK,c);for(let j=0;j<32&&i+j<d.length;j++)r[i+j]=d[i+j]^b[j]}return r}
function seal(l,d){const iv=new Uint8Array(16);if(window.crypto)crypto.getRandomValues(iv);else throw 0;const h=cat(iv,mix(iv,d));return cat(h,hmac(MK,cat(te(l),h)))}
function unseal(l,b){const h=b.subarray(0,-32),t=hmac(MK,cat(te(l),h));if(b.length<48||t.some((x,i)=>x!==b[b.length-32+i]))throw 0;return mix(h.subarray(0,16),h.subarray(16))}
const b64=b=>btoa(String.fromCharCode(...b)),unb64=s=>Uint8Array.from(atob(s),c=>c.charCodeAt(0));
const readList=async r=>JSON.parse(new TextDecoder().decode(unseal('s>',unb64(await r.text()))));
async function download(id,n){try{const r=await fetch(location.pathname+'/f/'+id,{cache:'no-store'});if(!r.ok)throw 0;const d=unseal('d>'+id,new Uint8Array(await r.arrayBuffer())),a=document.createElement('a');a.href=URL.createObjectURL(new Blob([d]));a.download=n;a.click();setTimeout(()=>URL.revokeObjectURL(a.href),1000)}catch{alert('The file could not be opened.')}}
document.addEventListener('keydown',e=>{const m=document.getElementById('t'),a=document.activeElement;if(e.ctrlKey||e.metaKey||e.altKey||e.key.length!==1||e.key===' '||!m||m.disabled||!m.offsetParent||(a&&/^(INPUT|TEXTAREA|SELECT)$/.test(a.tagName)))return;m.focus()});
const am=document.getElementById('a'),fi=document.getElementById('f');
am.onclick=e=>{e.stopPropagation();let m=document.getElementById('am');if(m){m.remove();return}m=el('div','amenu');m.id='am';for(const [n,acc,cap] of [['Photos','image/*'],['Videos','video/*'],['Camera','image/*','environment'],['Files','application/*,text/*,.mp3,.m4a,.wav,.ogg,.flac']]){const b=el('button','',n);b.type='button';b.onclick=()=>{fi.accept=acc;if(cap)fi.setAttribute('capture',cap);else fi.removeAttribute('capture');m.remove();fi.click()};m.append(b)}document.body.append(m)};
document.addEventListener('click',e=>{const m=document.getElementById('am');if(m&&!m.contains(e.target))m.remove()});
function copyMsg(t){const a=el('textarea');a.value=t;a.style.cssText='position:fixed;opacity:0';a.readOnly=true;document.body.append(a);a.select();let ok=false;try{ok=document.execCommand('copy')}catch{}a.remove();const n=el('div','toast',ok?'Message copied':'Could not copy');document.body.append(n);setTimeout(()=>n.remove(),1500)}
function hold(d,t){let at=0,x=0,y=0,held=false;d.onpointerdown=e=>{at=Date.now();x=e.clientX;y=e.clientY;held=false};d.onpointermove=e=>{if(Math.hypot(e.clientX-x,e.clientY-y)>10)at=0};const up=()=>{if(at&&!held&&Date.now()-at>=500){held=true;copyMsg(t)}at=0};d.onpointerup=up;d.ontouchend=up;d.oncontextmenu=e=>{e.preventDefault();if(!held){held=true;copyMsg(t)}};d.onclick=e=>{if(held)e.preventDefault()}}
function bubble(t){if(t[0]!=='\u0001'){const d=el('div','b');t.split(/(https?:\/\/[^\s<>"]+)/).forEach((s,i)=>{if(i%2){const a=el('a','url',s);a.href=s;a.target='_blank';a.rel='noopener noreferrer';d.append(a)}else if(s)d.append(s)});const c=el('button','cp','Copy');c.type='button';c.onclick=e=>{e.stopPropagation();copyMsg(t)};c.onpointerdown=c.onpointerup=e=>e.stopPropagation();d.append(c);hold(d,t);return d}const k=t.indexOf(':'),n=t.slice(k+1),a=el('a','b','\ud83d\udcce '+n);a.href=location.hash;a.onclick=e=>{e.preventDefault();download(t.slice(1,k),n)};return a}
async function upload(f){if(!f)return;if(f.size>10485760||!f.size){alert('Choose a file up to 10 MB.');return}$('s').disabled=$('a').disabled=true;try{const r=await fetch(location.pathname+'/f',{method:'POST',headers:{'X-Cid':cid,'X-Name':b64(seal('n>',te((name||'Guest').replace(/[\r\n]+/g,' ')+'\n'+f.name)))},body:seal('f>',new Uint8Array(await f.arrayBuffer()))});if(!r.ok)throw 0;load()}catch{alert('The file could not be sent.')}$('s').disabled=$('a').disabled=false}
const seenM=new Set();
function render(force){
const l=$('l'),near=l.scrollHeight-l.scrollTop-l.clientHeight<80;
const items=srv.map(m=>({n:m[0],t:m[1],at:m[2],me:m[3]===cid})).concat(pend.map(p=>({n:name||'Guest',t:p.t,at:p.at,me:true,p})));
l.replaceChildren();let prev=null;
if(!items.length){const e=el('div','empty');e.append(el('b','','No messages yet.'),el('br'),'Say hi. Everyone who opens this link will see it.');l.append(e)}
for(const i of items){
const w=el('div','m'+(i.me?' me':'')+(i.p?' '+i.p.s:''));
w.append(el('div','who',(i.me?(name||'Guest'):i.n)+' \u00b7 '+fmt(i.at)),bubble(i.t));
const who=i.me?'me':i.n;if(who===prev)w.classList.add('cont');prev=who;w.dataset.i=[...i.n][0].toUpperCase();w.style.setProperty('--h',[...i.n].reduce((a,c)=>(a*31+c.charCodeAt(0))%360,7));const k=who+i.at;if(seenM.has(k))w.classList.add('old');seenM.add(k);
if(!i.p){const x=el('div','ttl');x.dataset.at=i.at;w.append(x)}
if(i.p&&i.p.s==='send')w.append(el('div','who','Sending...'));
if(i.p&&i.p.s==='fail'){const r=el('div','err',i.p.e+' ');const b=el('button','lnk','Tap to retry');b.type='button';b.onclick=()=>send(i.p);r.append(b);w.append(r)}
l.append(w)}
if(near||force)l.scrollTop=l.scrollHeight;tick()}
async function load(){
if(busy)return;busy=true;
try{const r=await fetch(u,{cache:'no-store',headers:{'X-Cid':cid}});if(await gone(r))return;clk(r);glob(r);if(!r.ok)throw 0;const a=await readList(r);fails=0;conn(true);const s=JSON.stringify(a);if(s!==sig){sig=s;srv=a;render()}}
catch{if(++fails>=2)conn(false)}
busy=false}
async function send(p){
p.s='send';render(true);
try{const r=await fetch(u,{method:'POST',headers:{'X-Cid':cid},body:seal('m>',te(name+'\n'+p.t))});
if(await gone(r))return;clk(r);
if(!r.ok){p.s='fail';p.e='Not sent (error '+r.status+').';render(true);return}
srv=await readList(r);sig=JSON.stringify(srv);pend=pend.filter(x=>x!==p);conn(true);render(true)}
catch{p.s='fail';p.e='Not sent. Check that Web Chat is still running.';fails=2;conn(false);render(true)}}
function go(){
const t=$('t'),v=t.value.trim();if(!v)return;
t.value='';size();const p={t:v,at:Date.now(),s:'send',e:''};pend.push(p);send(p)}
function size(){const t=$('t');$('s').classList.toggle('idle',!t.value.trim());t.style.height='auto';t.style.height=Math.min(t.scrollHeight,120)+'px'}
function ask(){$('n').value=name;$('ask').hidden=false;$('n').focus()}
function named(){$('me').textContent=name||'Guest'}
$('nf').onsubmit=e=>{e.preventDefault();const v=$('n').value.trim().slice(0,30);if(!v){$('n').focus();return}name=v;try{localStorage.setItem('mi_name',v)}catch{}$('ask').hidden=true;named();render();$('t').focus()};
$('s').onclick=go;$('t').oninput=size;
$('t').onkeydown=e=>{if(e.key==='Enter'&&!e.shiftKey&&!e.isComposing){e.preventDefault();go()}};
function tick(){document.querySelectorAll('.ttl').forEach(x=>{const left=+x.dataset.at+LIFE-(Date.now()+skew);const m=x.parentNode;if(left<=0){x.textContent='disappearing...';return}const s=Math.ceil(left/1000);x.textContent='disappears in '+Math.floor(s/60)+':'+String(s%60).padStart(2,'0');x.classList.toggle('soon',s<=30);m.classList.toggle('fade',s<=30)})}
named();render();
if(KEY.length!==32)document.body.textContent='This link is incomplete. Scan the QR code again.';
const tm=setInterval(load,2000),tk=setInterval(tick,1000);load();
const dz=on=>document.body.style.boxShadow=on?'inset 0 0 0 4px #2b7fff':'';
addEventListener('dragover',e=>{if([...e.dataTransfer.types].includes('Files')){e.preventDefault();dz(true)}});
addEventListener('dragleave',e=>{if(!e.relatedTarget)dz(false)});
addEventListener('drop',async e=>{if(!e.dataTransfer.files.length)return;e.preventDefault();dz(false);for(const f of [...e.dataTransfer.files])await upload(f)});
</script>
""";
}
