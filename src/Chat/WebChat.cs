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
        if (once) lock (used) { if (!used.Add(Convert.ToHexString(head, 0, 16))) return null; }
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

    public static bool PostFromApp(string text)
    {
        if (!Running) return false;
        text = Cut(text, MaxText);
        if (text.Length == 0) return false;
        lock (msgs) { Prune(); Add("Laptop", text, AppCid); }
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

    static void Touch(IPAddress a) { lock (msgs) seen[Norm(a).ToString()] = DateTime.UtcNow; }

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
            server = s;
            url = $"http://{ip}:{((IPEndPoint)s.LocalEndpoint).Port}/{token}";
            _ = Task.Run(async () => { try { while (true) { var c = await s.AcceptTcpClientAsync(); _ = Serve(c, token, s); } } catch { } });
            return url;
        }
    }

    /// Stop: the chat is wiped and the app says "stopped" at once. The old listener stays up for 6 more seconds and answers every request with the
    /// "temporary chat has ended" page (410), so a browser that is still open says so instead of showing a plain connection error.
    public static void Stop()
    {
        TcpListener? old;
        lock (gate) { old = server; server = null; url = ""; }
        lock (msgs) { msgs.Clear(); seen.Clear(); files.Clear(); used.Clear(); version++; }
        if (old != null) _ = Task.Run(async () => { try { await Task.Delay(6000); } catch { } try { old.Stop(); } catch { } });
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

    static async Task Serve(TcpClient c, string token, TcpListener owner)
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
                await st.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}; charset=utf-8\r\nContent-Length: {data.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Now: {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}\r\nConnection: close\r\n\r\n"), limit.Token);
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
                    var sh = lines.FirstOrDefault(x => x.StartsWith("X-From:", StringComparison.OrdinalIgnoreCase));
                    var lh = lines.FirstOrDefault(x => x.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    if (!ReferenceEquals(server, owner) || lh == null || !int.TryParse(lh[15..].Trim(), out var size) || size <= 0 || size > MaxFile + 48) { await Refuse("413 Payload Too Large"); return; }
                    var body = new byte[size];
                    int got = Math.Min(n - end, size);
                    Array.Copy(buf, end, body, 0, got);
                    using var slow = new CancellationTokenSource(60_000);
                    while (got < size) { int x = await st.ReadAsync(body.AsMemory(got), slow.Token); if (x == 0) return; got += x; }
                    byte[]? plain = Open("f>", body), nameBytes = null;
                    try { nameBytes = Open("n>", Convert.FromBase64String(nh?[7..].Trim() ?? ""), false); } catch (FormatException) { }
                    if (plain == null || nameBytes == null) { await Send("403 Forbidden", "text/plain", "Wrong key"); return; }
                    var mark = Keep(Encoding.UTF8.GetString(nameBytes), plain);
                    if (mark == null || !ReferenceEquals(server, owner)) { await Send("413 Payload Too Large", "text/plain", "No room for this file"); return; }
                    if (!IsOwn(from.Address)) Touch(from.Address);
                    lock (msgs) Add(Cut(Uri.UnescapeDataString(sh?[7..].Trim() ?? "Guest"), MaxName), mark, cid);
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
            bool other = !IsOwn(from.Address);   // this laptop's own browser is not "another device"
            if (method == "GET" && path == page) { if (other) Touch(from.Address); await Send("200 OK", "text/html", Page); return; }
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
            if (path != page + "/m" || (method != "GET" && method != "POST")) { await Refuse("404 Not Found"); return; }
            if (other) Touch(from.Address);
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
.note{flex:none;font-size:12px;color:var(--dim);padding:6px var(--pad);border-bottom:1px solid var(--line)}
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
.shield{flex:none;width:34px;height:34px;border-radius:11px;background:color-mix(in srgb,var(--ok) 16%,transparent);color:var(--ok);display:flex;align-items:center;justify-content:center}
.sub{font-size:12px;color:var(--dim);margin-top:1px}
h1{line-height:1.15}
.pills{flex:none;display:flex;flex-wrap:wrap;gap:6px;font-size:12px;color:var(--dim);padding:8px var(--pad);border-bottom:1px solid var(--line)}
.pills span{display:inline-flex;align-items:center;gap:5px;border:1px solid var(--line);border-radius:999px;padding:3px 10px;background:var(--card)}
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
</style>
<body>
<header><div class=brand><div class=shield aria-hidden=true><svg width=20 height=20 viewBox="0 0 24 24" fill=none stroke=currentColor stroke-width=2 stroke-linecap=round stroke-linejoin=round><path d="M12 3l7 3v5c0 4.5-3 8-7 10-4-2-7-5.5-7-10V6z"/><path d="M9 12l2 2 4-4"/></svg></div><div><h1>Move It Temporary Chat</h1><div class=sub>Private to this Wi-Fi. Vanishes by itself.</div></div></div><div id=st role=status aria-live=polite><i></i><span id=stt>Connecting...</span></div></header>
<div class=pills><span>&#9201; Each message disappears after 5 minutes</span><span>&#128190; Nothing is saved</span><span>&#128246; Same Wi-Fi only, never the internet</span></div>
<div class=note>Messages and files are encrypted with a key that is only in this link. Use a network you trust. You are <b id=me></b> <button class=lnk id=cn type=button>Change name</button></div>
<div id=lost class=lost role=alert hidden>Connection lost. Trying again... If this stays, the server has probably been closed on the laptop.</div>
<main id=l aria-live=polite></main>
<footer><button id=a type=button aria-label="Attach a file" onclick="document.getElementById('f').click()">&#128206;</button><input id=f type=file hidden onchange="upload(this.files[0]);this.value=''"><textarea id=t rows=1 maxlength=2000 placeholder="Type a message" aria-label=Message></textarea><button id=s type=button>Send</button></footer>
<div class=ov id=ask hidden><form id=nf><h2>What is your name?</h2><p>Other people in this chat will see it. It is kept in this browser only.</p><input id=n maxlength=30 placeholder="Your name" aria-label="Your name" autocomplete=nickname><button type=submit>Start chatting</button></form></div>
<script>
const $=i=>document.getElementById(i),u=location.pathname+'/m';
let name='',cid='',srv=[],pend=[],fails=0,busy=false,sig='',ok=null,skew=0;const LIFE=300000;
function clk(r){const v=+r.headers.get('X-Now');if(v>0)skew=v-Date.now()}
async function gone(r){if(r.status!==410)return false;clearInterval(tm);clearInterval(tk);try{document.open();document.write(await r.text());document.close()}catch{document.body.textContent='The server has been closed.'}return true}
try{name=(localStorage.getItem('mi_name')||'').slice(0,30);cid=localStorage.getItem('mi_cid')||''}catch{}
if(!/^[0-9a-f]{32}$/.test(cid)){const a=new Uint8Array(16);(window.crypto||{getRandomValues:x=>x.forEach((_,i)=>x[i]=Math.random()*256)}).getRandomValues(a);cid=[...a].map(x=>x.toString(16).padStart(2,'0')).join('');try{localStorage.setItem('mi_cid',cid)}catch{}}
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
function bubble(t){if(t[0]!=='\u0001')return el('div','b',t);const k=t.indexOf(':'),n=t.slice(k+1),a=el('a','b','\ud83d\udcce '+n);a.href=location.hash;a.onclick=e=>{e.preventDefault();download(t.slice(1,k),n)};return a}
async function upload(f){if(!f)return;if(f.size>10485760||!f.size){alert('Choose a file up to 10 MB.');return}$('s').disabled=$('a').disabled=true;try{const r=await fetch(location.pathname+'/f',{method:'POST',headers:{'X-Cid':cid,'X-Name':b64(seal('n>',te(f.name))),'X-From':encodeURIComponent(name||'Guest')},body:seal('f>',new Uint8Array(await f.arrayBuffer()))});if(!r.ok)throw 0;load()}catch{alert('The file could not be sent.')}$('s').disabled=$('a').disabled=false}
function render(force){
const l=$('l'),near=l.scrollHeight-l.scrollTop-l.clientHeight<80;
const items=srv.map(m=>({n:m[0],t:m[1],at:m[2],me:m[3]===cid})).concat(pend.map(p=>({n:name||'Guest',t:p.t,at:p.at,me:true,p})));
l.replaceChildren();
if(!items.length){const e=el('div','empty');e.append(el('b','','No messages yet.'),el('br'),'Say hi. Everyone who opens this link will see it.');l.append(e)}
for(const i of items){
const w=el('div','m'+(i.me?' me':'')+(i.p?' '+i.p.s:''));
w.append(el('div','who',(i.me?(name||'Guest'):i.n)+' \u00b7 '+fmt(i.at)),bubble(i.t));
if(!i.p){const x=el('div','ttl');x.dataset.at=i.at;w.append(x)}
if(i.p&&i.p.s==='send')w.append(el('div','who','Sending...'));
if(i.p&&i.p.s==='fail'){const r=el('div','err',i.p.e+' ');const b=el('button','lnk','Tap to retry');b.type='button';b.onclick=()=>send(i.p);r.append(b);w.append(r)}
l.append(w)}
if(near||force)l.scrollTop=l.scrollHeight;tick()}
async function load(){
if(busy)return;busy=true;
try{const r=await fetch(u,{cache:'no-store'});if(await gone(r))return;clk(r);if(!r.ok)throw 0;const a=await readList(r);fails=0;conn(true);const s=JSON.stringify(a);if(s!==sig){sig=s;srv=a;render()}}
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
function size(){const t=$('t');t.style.height='auto';t.style.height=Math.min(t.scrollHeight,120)+'px'}
function ask(){$('n').value=name;$('ask').hidden=false;$('n').focus()}
function named(){$('me').textContent=name||'Guest'}
$('nf').onsubmit=e=>{e.preventDefault();const v=$('n').value.trim().slice(0,30);if(!v){$('n').focus();return}name=v;try{localStorage.setItem('mi_name',v)}catch{}$('ask').hidden=true;named();render();$('t').focus()};
$('cn').onclick=ask;$('s').onclick=go;$('t').oninput=size;
$('t').onkeydown=e=>{if(e.key==='Enter'&&!e.shiftKey&&!e.isComposing){e.preventDefault();go()}};
function tick(){document.querySelectorAll('.ttl').forEach(x=>{const left=+x.dataset.at+LIFE-(Date.now()+skew);const m=x.parentNode;if(left<=0){x.textContent='disappearing...';return}const s=Math.ceil(left/1000);x.textContent='disappears in '+Math.floor(s/60)+':'+String(s%60).padStart(2,'0');x.classList.toggle('soon',s<=30);m.classList.toggle('fade',s<=30)})}
named();render();if(!name)ask();
if(KEY.length!==32)document.body.textContent='This link is incomplete. Scan the QR code again.';
const tm=setInterval(load,2000),tk=setInterval(tick,1000);load();
</script>
""";
}
