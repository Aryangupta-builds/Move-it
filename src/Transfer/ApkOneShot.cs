using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MoveIt;

// "Don't have the app on your phone?" (Receive > Android > Looking for your phone).
// A tiny one-time server on a random port. It serves ONLY the Android app file (Companion\MoveIt-Companion.apk), nothing else.
// The link works once: it stops when the phone has downloaded the whole file, or after 3 minutes, or when Stop() is called.
// Anything but GET /a/<token> gets a 404 and does not use up the code. A wrong token never starts a download.
// Written, NOT compiled, NOT tested on a real phone.
public sealed class ApkOneShot
{
    public const int LifetimeSeconds = 180;
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(4));   // 8 characters, short enough to type
    public string Url { get; private set; } = "";
    public Action<bool>? Finished;   // true = the phone downloaded the file, false = timed out or stopped

    TcpListener? l;
    readonly CancellationTokenSource cts = new();
    int ended;   // 1 once Finished was raised
    int served;  // 1 once one download has started: a second request cannot start another

    public bool Start()
    {
        var path = WebShare.ApkPath(); if (path == null) return false;
        l = new TcpListener(IPAddress.Any, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        Url = $"http://{Net.LocalIp()}:{port}/a/{Token}";
        _ = Task.Run(() => Loop(path));
        _ = Task.Run(async () => { try { await Task.Delay(TimeSpan.FromSeconds(LifetimeSeconds), cts.Token); End(false); } catch { } });
        return true;
    }

    public void Stop() => End(false);

    void End(bool ok)
    {
        if (Interlocked.Exchange(ref ended, 1) == 1) return;
        try { cts.Cancel(); } catch { }
        try { l?.Stop(); } catch { }
        try { Finished?.Invoke(ok); } catch { }
    }

    async Task Loop(string apk)
    {
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var c = await l!.AcceptTcpClientAsync(cts.Token);
                _ = Task.Run(() => Handle(c, apk));
            }
        }
        catch { }
    }

    async Task Handle(TcpClient c, string apk)
    {
        using var _c = c;
        try
        {
            c.ReceiveTimeout = c.SendTimeout = 15000;
            using var s = c.GetStream();
            // read the request line only (headers are ignored); at most 4 KB, at most 5 s
            var buf = new byte[4096]; int n = 0;
            using var hdr = CancellationTokenSource.CreateLinkedTokenSource(cts.Token); hdr.CancelAfter(5000);
            while (n < buf.Length)
            {
                int r = await s.ReadAsync(buf.AsMemory(n), hdr.Token); if (r <= 0) break; n += r;
                if (Encoding.ASCII.GetString(buf, 0, n).Contains("\r\n\r\n")) break;
            }
            var line = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0].Split(' ');
            bool head = line.Length >= 2 && line[0] == "HEAD";
            bool good = line.Length >= 2 && (line[0] == "GET" || head)
                && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(line[1].Split('?')[0]), Encoding.ASCII.GetBytes("/a/" + Token));
            if (!good) { await Send(s, "404 Not Found", "text/plain", "Not found"); return; }
            if (Interlocked.CompareExchange(ref served, 1, 0) == 1) { await Send(s, "410 Gone", "text/plain", "This link was already used. Ask for a new code on the laptop."); return; }
            using var fs = new FileStream(apk, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true);
            var head1 = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/vnd.android.package-archive\r\nContent-Disposition: attachment; filename=\"MoveIt-Companion.apk\"\r\n" +
                $"Content-Length: {fs.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
            await s.WriteAsync(head1, cts.Token);
            if (head) { Interlocked.Exchange(ref served, 0); return; }
            var data = new byte[1 << 16]; int k; long sent = 0;
            while ((k = await fs.ReadAsync(data, cts.Token)) > 0) { await s.WriteAsync(data.AsMemory(0, k), cts.Token); sent += k; }
            await s.FlushAsync(cts.Token);
            if (sent == fs.Length) End(true);
        }
        catch { Interlocked.Exchange(ref served, 0); }   // the phone dropped half way: the same code may try again until it expires
    }

    static async Task Send(NetworkStream s, string status, string type, string body)
    {
        var b = Encoding.UTF8.GetBytes(body);
        var h = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}; charset=utf-8\r\nContent-Length: {b.Length}\r\nConnection: close\r\n\r\n");
        await s.WriteAsync(h); await s.WriteAsync(b);
    }
}
