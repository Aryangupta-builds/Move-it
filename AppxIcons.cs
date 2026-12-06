using System.Text.RegularExpressions;
using Windows.Management.Deployment;

namespace MoveIt;

// Logos of Microsoft Store / MSIX apps (Claude, Outlook for Windows ...). These apps have no uninstall entry with DisplayIcon and no real .exe icon,
// so AppIcons.cs finds nothing. Windows keeps their logo as PNG files inside the package folder, named in AppxManifest.xml.
// The package list comes from PackageManager.FindPackagesForUser("") (current user only, no administrator rights needed). It is read once per session.
// Only reading: nothing is installed or changed. Every step is wrapped in try/catch; a failure writes one line to the icon log and returns null.
static class AppxIcons
{
    sealed record Pkg(string Name, string Display, string Root);
    static List<Pkg>? all;
    static readonly object gate = new();

    static List<Pkg> Load()
    {
        var list = new List<Pkg>();
        try
        {
            foreach (var p in new PackageManager().FindPackagesForUser(""))
            {
                try
                {
                    if (p.IsFramework || p.IsResourcePackage || p.IsBundle) continue;   // libraries and language packs have no app logo
                    // Package.InstalledPath needs Windows 10.0.19041+; the app still runs on 17763, so older builds use InstalledLocation (same folder)
                    string? root = null;
                    if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) root = p.InstalledPath;
                    else { try { root = p.InstalledLocation?.Path; } catch { } }
                    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    string disp = ""; try { disp = p.DisplayName; } catch { }
                    list.Add(new Pkg(p.Id.Name, disp, root));
                }
                catch { }
            }
            AppIconStore.Log("store apps: read " + list.Count + " packages");
        }
        catch (Exception ex) { AppIconStore.Log("store apps: the package list could not be read (" + ex.GetType().Name + ": " + ex.Message + ")"); }
        return list;
    }

    // 0 = same name, 1 = one name inside the other (4+ letters), 99 = no match
    static int Rank(Pkg p, List<string> keys)
    {
        var tail = p.Name.Split('.').LastOrDefault() ?? "";
        var mine = new[] { AppIconIndex.Clean(p.Display), AppIconIndex.Clean(tail), AppIconIndex.Clean(p.Name.Replace(".", " ")) }.Where(k => k.Length >= 2).Distinct().ToList();
        if (mine.Any(m => keys.Contains(m))) return 0;
        if (mine.Any(m => m.Length >= 4 && keys.Any(k => k.Length >= 4 && (k.Contains(m) || m.Contains(k))))) return 1;
        return 99;
    }

    /// <summary>Path of the biggest logo PNG of the installed Store app that matches, or null.</summary>
    public static string? Find(string appName, string packageId)
    {
        List<Pkg> pk;
        lock (gate) { all ??= Load(); pk = all; }
        var tail = (packageId ?? "").Split('.').LastOrDefault() ?? "";
        var keys = new[] { AppIconIndex.Clean(appName), AppIconIndex.Clean(tail), AppIconIndex.Clean((packageId ?? "").Replace(".", " ")) }.Where(k => k.Length >= 2).Distinct().ToList();
        var hits = pk.Select(p => (p, r: Rank(p, keys))).Where(x => x.r < 99).OrderBy(x => x.r).Take(3).ToList();
        if (hits.Count == 0) { AppIconStore.Log("store apps: no package matches '" + appName + "'"); return null; }
        foreach (var (p, r) in hits)
        {
            var f = LogoFile(p.Root);
            AppIconStore.Log("store apps: package " + p.Name + " (rank " + r + ") -> " + (f ?? "no logo file found"));
            if (f != null) return f;
        }
        return null;
    }

    static string? LogoFile(string root)
    {
        string xml; try { xml = File.ReadAllText(Path.Combine(root, "AppxManifest.xml")); } catch { return null; }
        var rels = new List<string>();
        foreach (Match m in Regex.Matches(xml, @"\bSquare(?:44x44|71x71|150x150|310x310)Logo\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)) rels.Add(m.Groups[1].Value);
        var lg = Regex.Match(xml, @"<Logo>\s*([^<]+?)\s*</Logo>", RegexOptions.IgnoreCase); if (lg.Success) rels.Add(lg.Groups[1].Value);
        string? best = null; int bestPx = 0;
        string rootFull = Path.GetFullPath(root);
        foreach (var rel in rels.Distinct())
        {
            try
            {
                var full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', '\\')));
                if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;   // never leave the package folder
                var dir = Path.GetDirectoryName(full); var stem = Path.GetFileNameWithoutExtension(full);
                if (dir == null || !Directory.Exists(dir)) continue;
                // the manifest names "Assets\Square44x44Logo.png"; the real files are Square44x44Logo.scale-200.png, ...targetsize-256.png and so on
                foreach (var f in Directory.EnumerateFiles(dir, stem + "*.png"))
                {
                    if (Path.GetFileName(f).Contains("contrast", StringComparison.OrdinalIgnoreCase)) continue;   // high-contrast variants are black or white shapes
                    int px = PngSide(f);
                    if (px > bestPx && px <= 1024 && new FileInfo(f).Length <= 2 * 1024 * 1024) { best = f; bestPx = px; }
                }
            }
            catch { }
        }
        return best;
    }

    // the smaller side of a PNG, read from its header (0 = not a PNG)
    static int PngSide(string file)
    {
        try
        {
            using var fs = File.OpenRead(file); var h = new byte[24];
            if (fs.Read(h, 0, 24) < 24 || h[0] != 0x89 || h[1] != 0x50 || h[2] != 0x4E || h[3] != 0x47) return 0;
            int w = (h[16] << 24) | (h[17] << 16) | (h[18] << 8) | h[19], ht = (h[20] << 24) | (h[21] << 16) | (h[22] << 8) | h[23];
            return Math.Min(w, ht);
        }
        catch { return 0; }
    }
}
