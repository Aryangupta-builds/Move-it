using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// A small chat page for browsers on this network. Memory only, 5 minute life, random link.
static class WebChat
{
    const int MaxBody = 16000, MaxName = 30, MaxText = 2000;
    static readonly object gate = new();
    static TcpListener? server;
    static string url = "";
    static readonly List<(string from, string text, DateTime at)> msgs = new();
    public static bool Running => server != null;

    public static string Start()
    {
        lock (gate)
        {
            if (server != null) return url;   // already running: never leave a second listener behind
            var ip = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork && Local(a.Address))?.Address
                ?? throw new Exception("Join a local network first.");
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var s = new TcpListener(ip, 0);
            s.Start();
            server = s;
            url = $"http://{ip}:{((IPEndPoint)s.LocalEndpoint).Port}/{token}";
            _ = Task.Run(async () => { try { while (true) { var c = await s.AcceptTcpClientAsync(); _ = Serve(c, token); } } catch { } });
            return url;
        }
    }

    public static void Stop() { lock (gate) { server?.Stop(); server = null; url = ""; } lock (msgs) msgs.Clear(); }

    // loopback, private LAN and link-local only (the same visitors the Android page lets in)
    static bool Local(IPAddress a)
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
                var cl = lines.FirstOrDefault(x => x.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                if (cl != null && (!int.TryParse(cl[15..].Trim(), out len) || len < 0)) { await Refuse("400 Bad Request"); return; }
                if (len > MaxBody) { await Refuse("413 Payload Too Large"); return; }
            }

            var page = "/" + token;
            if (first.Length < 2) { await Refuse("400 Bad Request"); return; }
            var (method, path) = (first[0], first[1]);
            if (method == "GET" && path == page) { await Send("200 OK", "text/html", Page); return; }
            if (path != page + "/m" || (method != "GET" && method != "POST")) { await Refuse("404 Not Found"); return; }
            string json;
            lock (msgs)
            {
                msgs.RemoveAll(m => DateTime.UtcNow - m.at > TimeSpan.FromMinutes(5));
                if (method == "POST")
                {
                    var p = Encoding.UTF8.GetString(buf, end, len).Split('\n', 2);
                    var text = p.Length == 2 ? Cut(p[1], MaxText) : "";
                    var name = Cut(p[0], MaxName);
                    if (text.Length == 0) json = "";
                    else
                    {
                        msgs.Add((name.Length == 0 ? "Guest" : name, text, DateTime.UtcNow));
                        if (msgs.Count > 200) msgs.RemoveAt(0);
                        json = JsonSerializer.Serialize(msgs.Select(m => new[] { m.from, m.text }));
                    }
                }
                else json = JsonSerializer.Serialize(msgs.Select(m => new[] { m.from, m.text }));
            }
            if (json.Length == 0) await Send("400 Bad Request", "text/plain", "Empty message");
            else await Send("200 OK", "application/json", json);
        }
        catch { }
    }

    const string Page = """
<!doctype html><meta charset=utf-8><meta name=viewport content="width=device-width"><title>Move It Web Chat</title>
<body style="font-family:sans-serif;max-width:600px;margin:auto;padding:16px"><h3>Web Chat</h3><div id=l></div>
<input id=n placeholder=Name size=10 maxlength=30> <input id=t placeholder=Message maxlength=2000> <button onclick=send()>Send</button><p id=st role=status></p>
<script>
const u=location.pathname+'/m';
function show(a){l.replaceChildren(...a.map(m=>{const p=document.createElement('p');p.textContent=m[0]+': '+m[1];return p}))}
async function load(){try{const res=await fetch(u);if(res.ok)show(await res.json())}catch{}}
async function send(){
const v=t.value;if(!v.trim())return;
try{const res=await fetch(u,{method:'POST',body:n.value+'\n'+v});
if(!res.ok){st.textContent='Not sent (error '+res.status+').';return}
t.value='';st.textContent='';show(await res.json())}
catch{st.textContent='Not sent. Check that Web Chat is still running.'}}
setInterval(load,2000);load()
</script>
""";
}
