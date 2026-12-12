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
    static TcpListener? server;
    static readonly List<(string from, string text, DateTime at)> msgs = new();
    public static bool Running => server != null;

    public static string Start()
    {
        var ip = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address
            ?? throw new Exception("Join a network first.");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var s = server = new TcpListener(ip, 0);
        s.Start();
        _ = Task.Run(async () => { try { while (true) { var c = await s.AcceptTcpClientAsync(); _ = Serve(c, token); } } catch { } });
        return $"http://{ip}:{((IPEndPoint)s.LocalEndpoint).Port}/{token}";
    }

    public static void Stop() { server?.Stop(); server = null; lock (msgs) msgs.Clear(); }

    static async Task Serve(TcpClient c, string token)
    {
        using (c)
        try
        {
            using var limit = new CancellationTokenSource(5000);
            var st = c.GetStream();
            var buf = new byte[16384]; int n = 0, end = -1, len = 0;
            while (end < 0 || n < end + len)
            {
                int r = await st.ReadAsync(buf.AsMemory(n), limit.Token);
                if (r == 0) return;
                n += r;
                if (end < 0)
                {
                    int at = buf.AsSpan(0, n).IndexOf("\r\n\r\n"u8);
                    if (at < 0) continue;
                    end = at + 4;
                    var h = Encoding.ASCII.GetString(buf, 0, at).Split("\r\n").FirstOrDefault(x => x.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    if (h != null) len = int.Parse(h[15..]);
                    if (len < 0 || len > buf.Length - end) return;
                }
            }
            var first = Encoding.ASCII.GetString(buf, 0, end).Split(' ');
            if (!first[1].StartsWith("/" + token)) return;
            string type = "application/json", body;
            lock (msgs)
            {
                msgs.RemoveAll(m => DateTime.UtcNow - m.at > TimeSpan.FromMinutes(5));
                if (first[0] == "POST")
                {
                    var p = Encoding.UTF8.GetString(buf, end, len).Split('\n', 2);
                    if (p.Length == 2 && p[1].Trim().Length > 0) msgs.Add((p[0], p[1], DateTime.UtcNow));
                    if (msgs.Count > 200) msgs.RemoveAt(0);
                }
                body = JsonSerializer.Serialize(msgs.Select(m => new[] { m.from, m.text }));
            }
            if (first[1] == "/" + token) { type = "text/html"; body = Page; }
            var data = Encoding.UTF8.GetBytes(body);
            await st.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {type}; charset=utf-8\r\nContent-Length: {data.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), limit.Token);
            await st.WriteAsync(data, limit.Token);
        }
        catch { }
    }

    const string Page = """
<!doctype html><meta name=viewport content="width=device-width"><title>Move It Web Chat</title>
<body style="font-family:sans-serif;max-width:600px;margin:auto;padding:16px"><h3>Web Chat</h3><div id=l></div>
<input id=n placeholder=Name size=10> <input id=t placeholder=Message> <button onclick=send()>Send</button>
<script>
const u=location.pathname+'/m';
function show(a){l.replaceChildren(...a.map(m=>{const p=document.createElement('p');p.textContent=m[0]+': '+m[1];return p}))}
async function load(){show(await(await fetch(u)).json())}
async function send(){show(await(await fetch(u,{method:'POST',body:(n.value||'Guest')+'\n'+t.value})).json());t.value=''}
setInterval(load,2000);load()
</script>
""";
}
