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
    public static string Url { get { lock (gate) return url; } }

    /// one message for the Windows screen
    public readonly record struct Msg(string From, string Text, DateTime At, bool FromApp);

    /// changes every time the list changes (new message, expiry, stop): the screen redraws only when it differs
    public static int Version { get { lock (msgs) { Prune(); return version; } } }

    /// other devices whose page asked in the last 12 seconds. This laptop's own browser (loopback or its own address) never counts.
    public static int RemoteDevices { get { lock (msgs) { var now = DateTime.UtcNow; return seen.Count(k => now - k.Value < Alive); } } }

    public static List<Msg> Snapshot() { lock (msgs) { Prune(); return msgs.Select(m => new Msg(m.from, m.text, m.at, m.cid == AppCid)).ToList(); } }

    /// the laptop answers from inside the app; false when Web Chat is stopped or the text is empty
    public static bool PostFromApp(string text)
    {
        if (!Running) return false;
        text = Cut(text, MaxText);
        if (text.Length == 0) return false;
        lock (msgs) { Prune(); Add("Laptop", text, AppCid); }
        return true;
    }

    // callers hold lock (msgs)
    static void Prune() { if (msgs.RemoveAll(m => DateTime.UtcNow - m.at > Life) > 0) version++; }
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
            lock (msgs) { msgs.Clear(); seen.Clear(); version++; }   // a new run starts empty
            server = s;
            url = $"http://{ip}:{((IPEndPoint)s.LocalEndpoint).Port}/{token}";
            _ = Task.Run(async () => { try { while (true) { var c = await s.AcceptTcpClientAsync(); _ = Serve(c, token); } } catch { } });
            return url;
        }
    }

    public static void Stop() { lock (gate) { server?.Stop(); server = null; url = ""; } lock (msgs) { msgs.Clear(); seen.Clear(); version++; } }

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

    static async Task Serve(TcpClient c, string token)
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
                await st.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}; charset=utf-8\r\nContent-Length: {data.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n"), limit.Token);
                await st.WriteAsync(data, limit.Token);
            }
            async Task Refuse(string status)
            {
                await Send(status, "text/plain", status[4..]);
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
                var cl = lines.FirstOrDefault(x => x.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                if (cl != null && (!int.TryParse(cl[15..].Trim(), out len) || len < 0)) { await Refuse("400 Bad Request"); return; }
                if (len > MaxBody) { await Refuse("413 Payload Too Large"); return; }
            }

            var page = "/" + token;
            if (first.Length < 2) { await Refuse("400 Bad Request"); return; }
            var (method, path) = (first[0], first[1]);
            bool other = !IsOwn(from.Address);   // this laptop's own browser is not "another device"
            if (method == "GET" && path == page) { if (other) Touch(from.Address); await Send("200 OK", "text/html", Page); return; }
            if (path != page + "/m" || (method != "GET" && method != "POST")) { await Refuse("404 Not Found"); return; }
            if (other) Touch(from.Address);
            string json;
            lock (msgs)
            {
                Prune();
                if (method == "POST")
                {
                    var p = Encoding.UTF8.GetString(buf, end, len).Split('\n', 2);
                    var text = p.Length == 2 ? Cut(p[1], MaxText) : "";
                    var name = Cut(p[0], MaxName);
                    if (text.Length == 0) json = "";
                    else { Add(name, text, cid); json = Json(); }
                }
                else json = Json();
            }
            if (json.Length == 0) await Send("400 Bad Request", "text/plain", "Empty message");
            else await Send("200 OK", "application/json", json);
        }
        catch { }
    }

    const string Page = """
<!doctype html><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1,viewport-fit=cover"><meta name=color-scheme content="dark light"><title>Move It Web Chat</title>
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
<header><h1>Move It Web Chat</h1><div id=st role=status aria-live=polite><i></i><span id=stt>Connecting...</span></div></header>
<div class=note>Same network only. Messages disappear after 5 minutes, nothing is saved. Not encrypted: use a network you trust. You are <b id=me></b> <button class=lnk id=cn type=button>Change name</button></div>
<div id=lost class=lost role=alert hidden>Connection lost. Trying again... Check that Web Chat is still running on the laptop.</div>
<main id=l aria-live=polite></main>
<footer><textarea id=t rows=1 maxlength=2000 placeholder="Type a message" aria-label=Message></textarea><button id=s type=button>Send</button></footer>
<div class=ov id=ask hidden><form id=nf><h2>What is your name?</h2><p>Other people in this chat will see it. It is kept in this browser only.</p><input id=n maxlength=30 placeholder="Your name" aria-label="Your name" autocomplete=nickname><button type=submit>Start chatting</button></form></div>
<script>
const $=i=>document.getElementById(i),u=location.pathname+'/m';
let name='',cid='',srv=[],pend=[],fails=0,busy=false,sig='',ok=null;
try{name=(localStorage.getItem('mi_name')||'').slice(0,30);cid=localStorage.getItem('mi_cid')||''}catch{}
if(!/^[0-9a-f]{32}$/.test(cid)){const a=new Uint8Array(16);(window.crypto||{getRandomValues:x=>x.forEach((_,i)=>x[i]=Math.random()*256)}).getRandomValues(a);cid=[...a].map(x=>x.toString(16).padStart(2,'0')).join('');try{localStorage.setItem('mi_cid',cid)}catch{}}
const fmt=ms=>new Date(ms).toLocaleTimeString([],{hour:'numeric',minute:'2-digit'});
function conn(v){if(v===ok)return;ok=v;const s=$('st');s.className=v?'ok':'bad';$('stt').textContent=v?'Connected':'Connection lost';$('lost').hidden=v}
function el(tag,cls,text){const e=document.createElement(tag);if(cls)e.className=cls;if(text!==undefined)e.textContent=text;return e}
function render(force){
const l=$('l'),near=l.scrollHeight-l.scrollTop-l.clientHeight<80;
const items=srv.map(m=>({n:m[0],t:m[1],at:m[2],me:m[3]===cid})).concat(pend.map(p=>({n:name||'Guest',t:p.t,at:p.at,me:true,p})));
l.replaceChildren();
if(!items.length){const e=el('div','empty');e.append(el('b','','No messages yet.'),el('br'),'Say hi. Everyone who opens this link will see it.');l.append(e)}
for(const i of items){
const w=el('div','m'+(i.me?' me':'')+(i.p?' '+i.p.s:''));
w.append(el('div','who',(i.me?(name||'Guest'):i.n)+' \u00b7 '+fmt(i.at)),el('div','b',i.t));
if(i.p&&i.p.s==='send')w.append(el('div','who','Sending...'));
if(i.p&&i.p.s==='fail'){const r=el('div','err',i.p.e+' ');const b=el('button','lnk','Tap to retry');b.type='button';b.onclick=()=>send(i.p);r.append(b);w.append(r)}
l.append(w)}
if(near||force)l.scrollTop=l.scrollHeight}
async function load(){
if(busy)return;busy=true;
try{const r=await fetch(u,{cache:'no-store'});if(!r.ok)throw 0;const a=await r.json();fails=0;conn(true);const s=JSON.stringify(a);if(s!==sig){sig=s;srv=a;render()}}
catch{if(++fails>=2)conn(false)}
busy=false}
async function send(p){
p.s='send';render(true);
try{const r=await fetch(u,{method:'POST',headers:{'X-Cid':cid},body:name+'\n'+p.t});
if(!r.ok){p.s='fail';p.e='Not sent (error '+r.status+').';render(true);return}
srv=await r.json();sig=JSON.stringify(srv);pend=pend.filter(x=>x!==p);conn(true);render(true)}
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
named();render();if(!name)ask();
setInterval(load,2000);load()
</script>
""";
}
