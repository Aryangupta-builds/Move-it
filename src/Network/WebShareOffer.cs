using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// PC -> browser on the same network: the files chosen on the PC, addressed by number only (never by path). Needs the pairing code.
public sealed partial class WebShare
{
    volatile List<ShareItem> offered = new();
    public void Offer(IEnumerable<string> paths) => offered = LinkShare.Collect(paths).Take(LinkShare.MaxFiles).ToList();

    async Task ServeOffer(TcpClient c, NetworkStream s, string target, Dictionary<string, string> h)
    {
        // private network only; loopback is refused because an internet tunnel would arrive that way
        if (c.Client.RemoteEndPoint is not IPEndPoint ip || IPAddress.IsLoopback(ip.Address) || !LocalAddress.Is(ip.Address) || !CodeOk(Q(target, "c"), c))
        { await Reply(s, 403, "text/plain", "Not allowed"); return; }
        var list = offered;
        var route = target.Split('?')[0];
        if (route == "/offer") { await Reply(s, 200, "application/json", JsonSerializer.Serialize(list.Select(x => new { name = x.Rel, size = x.Size }))); return; }
        if (!int.TryParse(route["/get/".Length..], out var i) || i < 0 || i >= list.Count || !File.Exists(list[i].Path))
        { await Reply(s, 404, "text/plain", "Not found"); return; }

        using var fs = new FileStream(list[i].Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, true);
        long len = fs.Length, start = 0, end = len - 1;
        var etag = $"\"{len:x}-{File.GetLastWriteTimeUtc(list[i].Path).Ticks:x}\"";
        var status = "200 OK"; var extra = "";
        if (h.TryGetValue("range", out var range) && (!h.TryGetValue("if-range", out var ifr) || ifr == etag))
        {
            if (!HttpRange.TryParse(range, len, out start, out end)) { await Reply(s, 416, "text/plain", "Bad range"); return; }
            status = "206 Partial Content"; extra = $"Content-Range: bytes {start}-{end}/{len}\r\n";
        }
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        idle.CancelAfter(TimeSpan.FromMinutes(2));
        await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/octet-stream\r\nContent-Length: {end - start + 1}\r\n{extra}" +
            $"Accept-Ranges: bytes\r\nETag: {etag}\r\nContent-Disposition: attachment; filename*=UTF-8''{Uri.EscapeDataString(Path.GetFileName(list[i].Rel))}\r\n" +
            "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n"), idle.Token);
        fs.Position = start;
        var buf = new byte[1 << 16];
        for (long left = end - start + 1; left > 0;)
        {
            int n = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), idle.Token);
            if (n == 0) return;   // the file got shorter: the browser sees an incomplete download
            idle.CancelAfter(TimeSpan.FromMinutes(2));
            await s.WriteAsync(buf.AsMemory(0, n), idle.Token);
            left -= n;
        }
    }
}
