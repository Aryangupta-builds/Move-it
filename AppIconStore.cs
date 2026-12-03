using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MoveIt;

/// <summary>A cached logo file plus a hint whether the logo itself is light (so the UI can pick a dark tile behind it).</summary>
public sealed record AppIconResult(string Path, bool LogoIsLight, int Px = 0);

// Real app logos for the "Auto updater for apps" list. Per app, the first source that works wins:
//   1. the installed app itself: DisplayIcon / the program's .exe / Start Menu shortcut, read with NativeIcon.cs (real icon, up to 128 px, saved as PNG)
//   2. the winget manifest of the package (IconUrl)
//   3. the favicon / touch icon of the publisher's own site (taken from the same manifest), a picture of 64 px or more is preferred
//   4. nothing: the caller keeps its letter tile
// Results are cached on disk in %LOCALAPPDATA%\MoveIt\icons, keyed by package id + version. A failed lookup is remembered for 2 days
// so the list stays fast. CacheVer is part of every file name: when the lookup logic improves, bump it and all old results (and old misses)
// are ignored and removed once. Everything here runs in the background: the list never waits for an icon. Nothing is installed or changed.
static class AppIconStore
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "icons");
    static readonly SemaphoreSlim gate = new(3);                         // at most 3 lookups at once
    static readonly Dictionary<string, Task<AppIconResult?>> inflight = new();
    static readonly HttpClient http = MakeHttp();
    static bool pruned;
    const string CacheVer = "v2_";   // bump to throw away every cached logo and every cached miss
    const int MaxBytes = 2 * 1024 * 1024;
    static readonly TimeSpan MissTtl = TimeSpan.FromDays(2);

    static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("MoveIt-icons/1.4");
        return h;
    }

    static string Safe(string s) => Regex.Replace(s ?? "", @"[^A-Za-z0-9._+\-]", "_");

    /// <summary>Logo for one winget package, or null (keep the letter tile). Never throws.</summary>
    public static Task<AppIconResult?> GetAsync(string name, string id, string version)
    {
        var key = CacheVer + Safe(id) + "_" + Safe(version);
        lock (inflight)
        {
            if (!inflight.TryGetValue(key, out var t)) { t = Task.Run(() => Run(key, name, id, version)); inflight[key] = t; }
            return t;
        }
    }

    static async Task<AppIconResult?> Run(string key, string name, string id, string version)
    {
        await gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Dir);
            Prune();
            var hit = Directory.EnumerateFiles(Dir, key + ".*").FirstOrDefault(f => !f.EndsWith(".none"));
            if (hit != null) { var r = await Describe(hit); if (r != null) return r; TryDelete(hit); }
            var miss = Path.Combine(Dir, key + ".none");
            if (File.Exists(miss) && DateTime.UtcNow - File.GetLastWriteTimeUtc(miss) < MissTtl) return null;

            // 1. the installed app (real icon, 128 px)
            foreach (var c in await Task.Run(() => AppIconIndex.Candidates(name, id)))
            {
                var png = await NativeIcon.PngAsync(c.Path, c.Index);
                var local = png == null ? null : await Save(key, png);
                if (local != null) return local;
            }

            // 2 + 3. the winget manifest: its icon, then the publisher's site icon. The first picture of 64 px or more wins, otherwise the biggest one found.
            var meta = await Manifest(id, version);
            var urls = new List<string>();
            if (meta.IconUrl != null) urls.Add(meta.IconUrl);
            foreach (var home in meta.Homes) urls.AddRange(await FaviconCandidates(home));
            var web = await BestWeb(key, urls.Distinct().Take(8));
            if (web != null) return web;
            try { File.WriteAllText(miss, DateTime.UtcNow.ToString("o")); } catch { }
            return null;
        }
        catch { return null; }
        finally { gate.Release(); lock (inflight) inflight.Remove(key); }
    }

    // ---------- sources 2 + 3: pictures from the internet ----------
    static async Task<AppIconResult?> BestWeb(string key, IEnumerable<string> urls)
    {
        byte[]? best = null; int bestPx = 0;
        foreach (var url in urls)
        {
            var b = await Download(url);
            if (b == null || Ext(b) == null) continue;
            int px = await Pixels(b);
            if (px < 16) continue;                       // a 16 px favicon is better than a letter, but only when nothing bigger exists
            if (px > bestPx) { best = b; bestPx = px; }
            if (bestPx >= 64) break;
        }
        return best == null ? null : await Save(key, best);
    }

    // width of the biggest image inside the file (an .ico can hold several sizes); 0 = not a picture Windows can read
    static async Task<int> Pixels(byte[] b)
    {
        try
        {
            using var ms = new InMemoryRandomAccessStream();
            await ms.WriteAsync(b.AsBuffer()); ms.Seek(0);
            var dec = await BitmapDecoder.CreateAsync(ms);
            int best = (int)dec.PixelWidth;
            for (uint i = 1; i < dec.FrameCount && i < 12; i++) { var f = await dec.GetFrameAsync(i); best = Math.Max(best, (int)f.PixelWidth); }
            return best;
        }
        catch { return 0; }
    }

    // ---------- source 2: winget manifest (public winget-pkgs repository) ----------
    sealed record Meta(string? IconUrl, List<string> Homes);

    static async Task<Meta> Manifest(string id, string version)
    {
        var homes = new List<string>(); string? icon = null;
        try
        {
            var parts = id.Split('.');
            if (parts.Length < 2 || !Regex.IsMatch(version ?? "", @"^[A-Za-z0-9._+\-]+$") || !parts.All(p => Regex.IsMatch(p, @"^[A-Za-z0-9_+\-]+$"))) return new Meta(null, homes);
            var url = $"https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/{char.ToLowerInvariant(id[0])}/{string.Join('/', parts)}/{version}/{id}.locale.en-US.yaml";
            var yaml = await Text(url); if (yaml == null) return new Meta(null, homes);
            var m = Regex.Match(yaml, @"^\s*-?\s*IconUrl:\s*['""]?(https://[^\s'""]+)", RegexOptions.Multiline);
            if (m.Success) icon = m.Groups[1].Value;
            foreach (var key in new[] { "PackageUrl", "PublisherUrl" })
            {
                var h = Regex.Match(yaml, @"^\s*" + key + @":\s*['""]?(https://[^\s'""]+)", RegexOptions.Multiline);
                if (!h.Success || !Uri.TryCreate(h.Groups[1].Value, UriKind.Absolute, out var u)) continue;
                // a code-hosting page would only give GitHub's own logo, not the app's
                if (Regex.IsMatch(u.Host, @"(^|\.)(github\.com|gitlab\.com|sourceforge\.net|bitbucket\.org)$", RegexOptions.IgnoreCase)) continue;
                homes.Add(u.GetLeftPart(UriPartial.Path));
            }
        }
        catch { }
        return new Meta(icon, homes);
    }

    // ---------- source 3: the publisher's site icon ----------
    static async Task<List<string>> FaviconCandidates(string home)
    {
        var list = new List<string>();
        try
        {
            if (!Uri.TryCreate(home, UriKind.Absolute, out var page)) return list;
            var html = await Text(home);
            if (html != null)
            {
                var found = new List<(int rank, string url)>();
                foreach (Match m in Regex.Matches(html, @"<link\b[^>]*>", RegexOptions.IgnoreCase))
                {
                    var tag = m.Value;
                    var rel = Regex.Match(tag, @"\brel\s*=\s*['""]([^'""]+)['""]", RegexOptions.IgnoreCase).Groups[1].Value.ToLowerInvariant();
                    var href = Regex.Match(tag, @"\bhref\s*=\s*['""]([^'""]+)['""]", RegexOptions.IgnoreCase).Groups[1].Value;
                    if (href.Length == 0 || !rel.Contains("icon") || rel.Contains("mask-icon") || href.Contains(".svg", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!Uri.TryCreate(page, System.Net.WebUtility.HtmlDecode(href), out var abs)) continue;
                    found.Add((rel.Contains("apple-touch-icon") ? 0 : abs.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? 1 : 2, abs.ToString()));
                }
                list.AddRange(found.OrderBy(x => x.rank).Select(x => x.url).Distinct().Take(2));
            }
            list.Add(new Uri(page, "/favicon.ico").ToString());
        }
        catch { }
        return list.Where(u => u.StartsWith("https://")).ToList();
    }

    // ---------- small helpers ----------
    static async Task<string?> Text(string url)
    {
        try
        {
            using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!r.IsSuccessStatusCode || r.Content.Headers.ContentLength > 400_000) return null;
            return await r.Content.ReadAsStringAsync();
        }
        catch { return null; }
    }

    static async Task<byte[]?> Download(string url)
    {
        try
        {
            if (!url.StartsWith("https://")) return null;
            using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!r.IsSuccessStatusCode || r.Content.Headers.ContentLength > MaxBytes) return null;
            var b = await r.Content.ReadAsByteArrayAsync();
            return b.Length is < 100 or > MaxBytes ? null : b;
        }
        catch { return null; }
    }

    // file type by its first bytes (the server's word is not trusted); SVG and anything unknown is refused
    static string? Ext(byte[] b)
    {
        if (b.Length < 12) return null;
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "png";
        if (b[0] == 0xFF && b[1] == 0xD8) return "jpg";
        if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46) return "gif";
        if (b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0) return "ico";
        if (b[0] == 0x42 && b[1] == 0x4D) return "bmp";
        return null;
    }

    // writes the file, then checks that Windows can really decode it. A broken download never reaches the UI.
    static async Task<AppIconResult?> Save(string key, byte[] bytes)
    {
        var ext = Ext(bytes); if (ext == null) return null;
        var path = Path.Combine(Dir, key + "." + ext);
        try { await File.WriteAllBytesAsync(path, bytes); } catch { return null; }
        var r = await Describe(path);
        if (r == null) TryDelete(path);
        return r;
    }

    // decodes a small copy: proves the file is a real image and tells whether the logo is mostly light
    static async Task<AppIconResult?> Describe(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var dec = await BitmapDecoder.CreateAsync(fs.AsRandomAccessStream());
            if (dec.PixelWidth < 8 || dec.PixelHeight < 8) return null;
            var tr = new BitmapTransform { ScaledWidth = 16, ScaledHeight = 16 };
            var px = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, tr, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var d = px.DetachPixelData(); double sum = 0; int n = 0;
            for (int i = 0; i + 3 < d.Length; i += 4)
            {
                if (d[i + 3] < 40) continue;   // transparent pixels do not count
                sum += (0.114 * d[i] + 0.587 * d[i + 1] + 0.299 * d[i + 2]) / 255.0; n++;
            }
            if (n < 6) return null;   // an empty / fully transparent picture is no logo
            return new AppIconResult(path, sum / n > 0.75, (int)dec.PixelWidth);
        }
        catch { return null; }
    }

    static void TryDelete(string p) { try { File.Delete(p); } catch { } }

    // once per session: remove files of an older CacheVer and icon files nobody touched for 60 days
    static void Prune()
    {
        if (pruned) return; pruned = true;
        try
        {
            foreach (var f in Directory.EnumerateFiles(Dir))
                if (!Path.GetFileName(f).StartsWith(CacheVer) || DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(60)) TryDelete(f);   // old cache version = old misses too: gone once
        }
        catch { }
    }
}
