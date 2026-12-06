using System.Diagnostics;

namespace MoveIt;

// CLEANUP ENGINE, part 3: what to look for and how to clean it.
// Two tiers: SAFE (caches and leftovers that apps rebuild by themselves, ticked by default) and YOUR CALL (things only the user can judge:
// old installers, big old downloads, unplayed games, uninstalled-app folders... never ticked, always confirmed).

public enum CleanSafety { Safe, Review }

public enum CleanAction
{
    Delete,                 // files are deleted (for a folder: its contents, the folder stays)
    EmptyRecycleBin,
    SteamUninstall,         // handed to Steam's own uninstaller
    OpenSettings,           // only Windows can remove it safely: open Settings
    TurnOffHibernation,     // powercfg turns hibernation off, which removes hiberfil.sys
}

public sealed class CleanupItem
{
    public required string Name { get; init; }
    public required IReadOnlyList<string> Paths { get; init; }
    public string Path => Paths.Count > 0 ? Paths[0] : "";
    public long Size { get; set; }
    public int FileCount { get; set; }
    public bool IsFile { get; init; }
    public bool WholeFolder { get; init; }          // the folder itself is removed (or recycled), not just its contents
    public string? Detail { get; init; }
    public TimeSpan? MinAge { get; init; }          // only files older than this are measured and deleted
    public string? AppId { get; init; }             // Steam app id
}

public sealed class CleanupCategory
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string Glyph { get; init; }
    public CleanSafety Safety { get; init; } = CleanSafety.Safe;
    public CleanAction Action { get; init; } = CleanAction.Delete;
    public bool SelectedByDefault { get; init; }
    public bool ShowItems { get; init; } = true;
    public bool Blocked { get; set; }
    public string? Note { get; set; }
    public List<CleanupItem> Items { get; } = new();
    public long Size => Items.Sum(i => i.Size);
}

public static class CleanCatalog
{
    public static CleanupCategory Create(string id) => id switch
    {
        "recycle" => new CleanupCategory { Id = id, Title = "Recycle Bin", Glyph = "\uE74D", Description = "Things you already deleted. They still use space until the bin is emptied.", Action = CleanAction.EmptyRecycleBin, SelectedByDefault = true, ShowItems = false },
        "temp" => new CleanupCategory { Id = id, Title = "Temporary files", Glyph = "\uE916", Description = "Leftovers that apps make while they work and forget to remove. Only files older than a day.", SelectedByDefault = true },
        "browser" => new CleanupCategory { Id = id, Title = "Browser cache", Glyph = "\uE774", Description = "Saved copies of websites. You stay logged in, sites may load a little slower once.", SelectedByDefault = true },
        "apps" => new CleanupCategory { Id = id, Title = "App caches", Glyph = "\uE71D", Description = "Cached data of Discord, VS Code, Spotify, Teams and other apps. They build it again when needed.", SelectedByDefault = true },
        "shaders" => new CleanupCategory { Id = id, Title = "Graphics shader cache", Glyph = "\uE790", Description = "Game graphics your graphics card prepared in advance. Safe to clear, but the next game start can stutter a little.", SelectedByDefault = false },
        "crash" => new CleanupCategory { Id = id, Title = "Crash reports", Glyph = "\uEBE8", Description = "Reports that Windows saves when an app crashes. Only useful to developers.", SelectedByDefault = true },
        "windows" => new CleanupCategory { Id = id, Title = "Windows Update leftovers", Glyph = "\uE895", Description = "Update files Windows already installed but keeps, and Windows' own temporary files.", SelectedByDefault = true },
        "installers" => new CleanupCategory { Id = id, Title = "Old installers", Glyph = "\uE7B8", Safety = CleanSafety.Review, Description = "Setup files in your Downloads that you most likely already ran. Only the ones older than a week." },
        "downloads" => new CleanupCategory { Id = id, Title = "Big old downloads", Glyph = "\uE896", Safety = CleanSafety.Review, Description = "Large files in your Downloads that you did not touch for over a month: old videos, ISOs, zips." },
        "games" => new CleanupCategory { Id = id, Title = "Games you did not play", Glyph = "\uE7FC", Safety = CleanSafety.Review, Description = "Steam games not opened for 2 months or more. Uninstall them through Steam, you can install them again anytime.", Action = CleanAction.SteamUninstall },
        "winold" => new CleanupCategory { Id = id, Title = "Previous Windows version", Glyph = "\uE81C", Safety = CleanSafety.Review, Description = "A backup of your old Windows from the last big update. You only need it to go back.", Action = CleanAction.OpenSettings, ShowItems = false },
        "leftovers" => new CleanupCategory { Id = id, Title = "Leftovers of uninstalled apps", Glyph = "\uE8B7", Safety = CleanSafety.Review, Description = "Folders in AppData that match nothing installed and did not change for 3 months. Check each one: some apps leave saves or settings behind on purpose." },
        "hibernation" => new CleanupCategory { Id = id, Title = "Hibernation file", Glyph = "\uE7E8", Safety = CleanSafety.Review, Description = "A hidden file as big as your memory that Windows keeps for hibernate and Fast Startup. If you never hibernate, turning it off gives the space back.", Action = CleanAction.TurnOffHibernation, ShowItems = false },
        _ => throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown cleanup category"),
    };
}

public sealed class CleanScanContext
{
    public bool IsAdmin { get; init; }
    public CancellationToken Token { get; init; }

    readonly Lazy<List<FileInfo>> downloads = new(LoadDownloads);
    public List<FileInfo> DownloadFiles => downloads.Value;

    static List<FileInfo> LoadDownloads()
    {
        try
        {
            var d = new DirectoryInfo(CleanEnv.Downloads);
            if (!d.Exists) return new List<FileInfo>();
            return d.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }).ToList();
        }
        catch { return new List<FileInfo>(); }
    }
}

public sealed record CleanScanStep(string Id, string Title, Func<CleanScanContext, CleanupCategory?> Run);

// each step looks in a few well-known places and reports what it found. Nothing here deletes.
public static class CleanScanner
{
    static readonly TimeSpan OneDay = TimeSpan.FromDays(1);

    static readonly HashSet<string> InstallerExt = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle" };

    public static readonly IReadOnlyList<CleanScanStep> Steps = new List<CleanScanStep>
    {
        new("recycle", "Recycle Bin", RecycleBin),
        new("temp", "Temporary files", Temp),
        new("browser", "Browser cache", Browsers),
        new("apps", "App caches", Apps),
        new("shaders", "Shader cache", Shaders),
        new("crash", "Crash reports", Crashes),
        new("windows", "Windows Update leftovers", WindowsLeftovers),
        new("installers", "Old installers", Installers),
        new("downloads", "Big old downloads", BigDownloads),
        new("games", "Unplayed games", Games),
        new("winold", "Previous Windows version", WindowsOld),
        new("hibernation", "Hibernation file", HibernationFile),
        new("leftovers", "Uninstalled app leftovers", Leftovers),
    };

    // ---------- helpers ----------

    static CleanupItem? Item(string name, TimeSpan? minAge, CancellationToken ct, IEnumerable<string> paths)
    {
        var existing = paths.Where(CleanOps.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (existing.Count == 0) return null;
        long size = 0; int files = 0;
        foreach (var p in existing) { var (b, f) = CleanOps.Measure(p, minAge, ct); size += b; files += f; }
        if (size <= 0) return null;
        return new CleanupItem { Name = name, Paths = existing, Size = size, FileCount = files, MinAge = minAge, Detail = $"{files:N0} {CleanFmt.Files(files)}" };
    }

    static void Add(CleanupCategory c, CleanupItem? i) { if (i != null) c.Items.Add(i); }

    static CleanupCategory Sorted(CleanupCategory c) { c.Items.Sort((a, b) => b.Size.CompareTo(a.Size)); return c; }

    static string[] Subdirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    static List<string> Running(params (string Proc, string Name)[] apps)
    {
        var list = new List<string>();
        foreach (var (proc, name) in apps)
        {
            try
            {
                var ps = Process.GetProcessesByName(proc);
                if (ps.Length > 0 && !list.Contains(name)) list.Add(name);
                foreach (var p in ps) p.Dispose();
            }
            catch { }
        }
        return list;
    }

    static string? RunningNote(List<string> names)
    {
        if (names.Count == 0) return null;
        var who = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        return $"{who} is running now. Some files are locked: close it to clean everything.";
    }

    static DateTime Touched(FileInfo f) => f.CreationTime > f.LastWriteTime ? f.CreationTime : f.LastWriteTime;

    // ---------- steps ----------

    static CleanupCategory? RecycleBin(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("recycle");
        var (size, count) = CleanNative.QueryRecycleBin();
        if (size > 0) cat.Items.Add(new CleanupItem { Name = "Recycle Bin", Paths = new[] { "shell:RecycleBinFolder" }, Size = size, Detail = $"{count:N0} {CleanFmt.Items((int)Math.Min(count, int.MaxValue))}" });
        return cat;
    }

    static CleanupCategory? Temp(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("temp");
        Add(cat, Item("Your temp folder", OneDay, c.Token, new[] { CleanEnv.Temp }));
        return cat;
    }

    static readonly (string Name, string UserData)[] Chromium =
    {
        ("Google Chrome", CleanEnv.L("Google", "Chrome", "User Data")),
        ("Microsoft Edge", CleanEnv.L("Microsoft", "Edge", "User Data")),
        ("Brave", CleanEnv.L("BraveSoftware", "Brave-Browser", "User Data")),
        ("Vivaldi", CleanEnv.L("Vivaldi", "User Data")),
        ("Chromium", CleanEnv.L("Chromium", "User Data")),
    };

    static IEnumerable<string> ChromiumCaches(string userData)
    {
        if (!Directory.Exists(userData)) yield break;
        yield return Path.Combine(userData, "ShaderCache");
        yield return Path.Combine(userData, "GrShaderCache");
        yield return Path.Combine(userData, "GraphiteDawnCache");
        foreach (var dir in Subdirs(userData))
        {
            var n = Path.GetFileName(dir);
            if (n == "Default" || n == "Guest Profile" || n.StartsWith("Profile ", StringComparison.Ordinal))
            {
                yield return Path.Combine(dir, "Cache");
                yield return Path.Combine(dir, "Code Cache");
                yield return Path.Combine(dir, "GPUCache");
            }
        }
    }

    static CleanupCategory? Browsers(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("browser");
        foreach (var (name, ud) in Chromium) Add(cat, Item(name, null, c.Token, ChromiumCaches(ud)));
        Add(cat, Item("Firefox", null, c.Token, Subdirs(CleanEnv.L("Mozilla", "Firefox", "Profiles")).Select(p => Path.Combine(p, "cache2"))));
        Add(cat, Item("Opera", null, c.Token, new[] { CleanEnv.L("Opera Software", "Opera Stable", "Cache"), CleanEnv.L("Opera Software", "Opera GX Stable", "Cache") }));
        if (cat.Items.Count > 0)
            cat.Note = RunningNote(Running(("chrome", "Chrome"), ("msedge", "Edge"), ("firefox", "Firefox"), ("brave", "Brave"), ("opera", "Opera"), ("vivaldi", "Vivaldi")));
        return Sorted(cat);
    }

    static CleanupCategory? Apps(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("apps");
        string[] bits = { "Cache", "Code Cache", "GPUCache" };
        IEnumerable<string> Bits(string root) => bits.Select(b => Path.Combine(root, b));

        Add(cat, Item("Discord", null, c.Token, new[] { "discord", "discordptb", "discordcanary" }.SelectMany(d => Bits(CleanEnv.R(d)))));
        Add(cat, Item("Slack", null, c.Token, Bits(CleanEnv.R("Slack"))));
        Add(cat, Item("Microsoft Teams (classic)", null, c.Token, Bits(CleanEnv.R("Microsoft", "Teams"))));
        // new Teams keeps its web cache in WebView2 profiles; settings and sign-in live elsewhere
        Add(cat, Item("Microsoft Teams", null, c.Token,
            Subdirs(CleanEnv.L("Packages", "MSTeams_8wekyb3d8bbwe", "LocalCache", "Microsoft", "MSTeams", "EBWebView"))
                .Where(p => Path.GetFileName(p) is var n && (n == "Default" || n.StartsWith("WV2Profile", StringComparison.Ordinal)))
                .SelectMany(b => Bits(b))));
        // Spotify's streaming cache (Data) and its built-in browser cache. Offline downloads (Storage) are left alone.
        Add(cat, Item("Spotify", null, c.Token,
            Bits(CleanEnv.L("Spotify", "Browser")).Append(CleanEnv.L("Spotify", "Data")).Append(CleanEnv.L("Packages", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0", "LocalCache", "Spotify", "Data"))));
        Add(cat, Item("Epic Games Launcher", null, c.Token, Subdirs(CleanEnv.L("EpicGamesLauncher", "Saved")).Where(p => Path.GetFileName(p).StartsWith("webcache", StringComparison.OrdinalIgnoreCase))));
        Add(cat, Item("VS Code", null, c.Token, Bits(CleanEnv.R("Code")).Append(CleanEnv.R("Code", "CachedData")).Append(CleanEnv.R("Code", "CachedExtensionVSIXs"))));
        Add(cat, Item("Steam's web browser", null, c.Token, new[] { CleanEnv.L("Steam", "htmlcache") }));
        // game launchers embed a Chromium browser: only its cache folders are cleaned, never logins or game data
        Add(cat, Item("Battle.net", null, c.Token, CleanCacheFinder.ChromiumCachesUnder(CleanEnv.L("Battle.net"))));
        Add(cat, Item("EA app", null, c.Token, CleanCacheFinder.ChromiumCachesUnder(CleanEnv.L("Electronic Arts", "EA Desktop"))));
        Add(cat, Item("Ubisoft Connect", null, c.Token, CleanCacheFinder.ChromiumCachesUnder(CleanEnv.L("Ubisoft Game Launcher"))));
        Add(cat, Item("Riot Client", null, c.Token, CleanCacheFinder.ChromiumCachesUnder(CleanEnv.L("Riot Games", "Riot Client"))));
        Add(cat, Item("GOG Galaxy", null, c.Token, CleanCacheFinder.ChromiumCachesUnder(CleanEnv.L("GOG.com", "Galaxy"))));
        // developer caches: they download again on the next build
        Add(cat, Item("npm cache", null, c.Token, new[] { CleanEnv.L("npm-cache", "_cacache") }));
        Add(cat, Item("pip cache", null, c.Token, new[] { CleanEnv.L("pip", "Cache") }));
        Add(cat, Item("Yarn cache", null, c.Token, new[] { CleanEnv.L("Yarn", "Cache") }));
        Add(cat, Item("NuGet web cache", null, c.Token, new[] { CleanEnv.L("NuGet", "v3-cache") }));
        if (cat.Items.Count > 0)
            cat.Note = RunningNote(Running(("Discord", "Discord"), ("slack", "Slack"), ("Code", "VS Code"), ("Teams", "Teams"), ("ms-teams", "Teams"), ("Spotify", "Spotify"),
                ("EpicGamesLauncher", "Epic Games Launcher"), ("Battle.net", "Battle.net"), ("EADesktop", "EA app"), ("upc", "Ubisoft Connect"),
                ("RiotClientServices", "Riot Client"), ("GalaxyClient", "GOG Galaxy")));
        return Sorted(cat);
    }

    static CleanupCategory? Shaders(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("shaders");
        Add(cat, Item("DirectX", null, c.Token, new[] { CleanEnv.L("D3DSCache") }));
        Add(cat, Item("NVIDIA", null, c.Token, new[] { CleanEnv.L("NVIDIA", "DXCache"), CleanEnv.L("NVIDIA", "GLCache"), CleanEnv.L("NVIDIA Corporation", "NV_Cache"), CleanEnv.PD("NVIDIA Corporation", "NV_Cache") }));
        Add(cat, Item("AMD", null, c.Token, new[] { CleanEnv.L("AMD", "DxCache"), CleanEnv.L("AMD", "DxcCache"), CleanEnv.L("AMD", "GLCache"), CleanEnv.L("AMD", "VkCache") }));
        Add(cat, Item("Intel", null, c.Token, new[] { CleanEnv.L("Intel", "ShaderCache") }));
        Add(cat, Item("Steam games", null, c.Token, CleanSteam.Libraries().Select(l => Path.Combine(l, "steamapps", "shadercache"))));
        return Sorted(cat);
    }

    static CleanupCategory? Crashes(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("crash");
        Add(cat, Item("App crash dumps", null, c.Token, new[] { CleanEnv.L("CrashDumps") }));
        Add(cat, Item("Windows error reports", null, c.Token, new[] { CleanEnv.L("Microsoft", "Windows", "WER") }));
        return Sorted(cat);
    }

    static CleanupCategory? WindowsLeftovers(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("windows");
        if (!c.IsAdmin)
        {
            cat.Blocked = true;
            cat.Note = "Windows locks these. Start Move It as administrator to check them.";
            return cat;
        }
        Add(cat, Item("Downloaded updates", null, c.Token, new[] { CleanEnv.W("SoftwareDistribution", "Download") }));
        Add(cat, Item("Delivery Optimization", null, c.Token, new[] { CleanEnv.W("ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache") }));
        Add(cat, Item("Windows temp folder", OneDay, c.Token, new[] { CleanEnv.W("Temp") }));
        Add(cat, Item("System crash dumps", null, c.Token, new[] { CleanEnv.W("Minidump"), CleanEnv.W("MEMORY.DMP"), CleanEnv.PD("Microsoft", "Windows", "WER", "ReportArchive"), CleanEnv.PD("Microsoft", "Windows", "WER", "ReportQueue") }));
        return Sorted(cat);
    }

    static CleanupCategory? Installers(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("installers");
        var cutoff = DateTime.Now.AddDays(-7);
        foreach (var f in c.DownloadFiles)
        {
            try
            {
                if (!InstallerExt.Contains(f.Extension)) continue;
                // only loose files in Downloads itself: .exe files inside extracted folders are usually portable apps, not installers
                if (!string.Equals(f.DirectoryName?.TrimEnd('\\'), CleanEnv.Downloads.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                var t = Touched(f);
                if (t > cutoff) continue;
                cat.Items.Add(new CleanupItem { Name = f.Name, Paths = new[] { f.FullName }, Size = f.Length, FileCount = 1, IsFile = true, Detail = "Downloaded " + CleanFmt.Ago(t) });
            }
            catch { }
        }
        return Sorted(cat);
    }

    static CleanupCategory? BigDownloads(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("downloads");
        const long minSize = 250L * 1024 * 1024;
        var cutoff = DateTime.Now.AddDays(-30);
        foreach (var f in c.DownloadFiles)
        {
            try
            {
                if (f.Length < minSize || InstallerExt.Contains(f.Extension)) continue;
                var t = Touched(f);
                if (f.LastAccessTime > t) t = f.LastAccessTime;
                if (t > cutoff) continue;
                cat.Items.Add(new CleanupItem { Name = f.Name, Paths = new[] { f.FullName }, Size = f.Length, FileCount = 1, IsFile = true, Detail = "Not touched since " + CleanFmt.Ago(t) });
            }
            catch { }
        }
        return Sorted(cat);
    }

    static CleanupCategory? Games(CleanScanContext c)
    {
        var cat = CleanCatalog.Create("games");
        var cutoff = DateTime.Now.AddDays(-60);
        foreach (var g in CleanSteam.Games())
        {
            if (g.Size < 1L << 30) continue;
            if (g.LastPlayed is { } lp && lp > cutoff) continue;
            cat.Items.Add(new CleanupItem { Name = g.Name, Paths = new[] { g.InstallPath }, Size = g.Size, AppId = g.AppId, Detail = g.LastPlayed is { } p ? "Last played " + CleanFmt.Ago(p) : "Never played" });
        }
        return Sorted(cat);
    }

    static CleanupCategory? Leftovers(CleanScanContext c)
    {
        var found = CleanLeftovers.Find(CleanLeftovers.DefaultRoots(), CleanLeftovers.InstalledNames(), DateTime.UtcNow, c.Token);
        if (found.Count == 0) return null;
        var cat = CleanCatalog.Create("leftovers");
        foreach (var l in found)
            cat.Items.Add(new CleanupItem { Name = Path.GetFileName(l.Path), Paths = new[] { l.Path }, Size = l.Size, WholeFolder = true,
                Detail = $"In {Path.GetFileName(Path.GetDirectoryName(l.Path)!)}, last changed {CleanFmt.Ago(l.LastChange)}" });
        return cat;
    }

    static CleanupCategory? HibernationFile(CleanScanContext c)
    {
        var size = CleanHibernation.FileSize();
        if (size <= 0) return null;
        var cat = CleanCatalog.Create("hibernation");
        cat.Items.Add(new CleanupItem { Name = "hiberfil.sys", Paths = new[] { CleanHibernation.FilePath }, Size = size });
        return cat;
    }

    static CleanupCategory? WindowsOld(CleanScanContext c)
    {
        var p = Path.Combine(CleanEnv.SystemRoot, "Windows.old");
        if (!Directory.Exists(p)) return null;
        var (b, _) = CleanOps.Measure(p, null, c.Token);
        var cat = CleanCatalog.Create("winold");
        cat.Items.Add(new CleanupItem { Name = "Windows.old", Paths = new[] { p }, Size = b });
        return cat;
    }
}

public sealed record CleanJob(CleanupCategory Category, IReadOnlyList<CleanupItem> Items);

// Recycled = bytes moved to the Recycle Bin (not counted in Freed: the space only comes back when the bin is emptied)
public sealed record CleanResult(long Freed, long Skipped, int Files, long Recycled = 0);

public static class CleanRunner
{
    // recycleReview: "your call" files go to the Recycle Bin instead of being deleted
    public static CleanResult Run(IReadOnlyList<CleanJob> jobs, IProgress<(double Fraction, string Step)>? progress, bool recycleReview = false, CancellationToken ct = default)
    {
        long total = Math.Max(1, jobs.Sum(j => j.Items.Sum(i => i.Size)));
        long done = 0, freed = 0, skipped = 0, recycled = 0; int files = 0;

        // empty the bin BEFORE recycling anything, so this cleanup never wipes the files it just recycled
        if (recycleReview) jobs = jobs.OrderBy(j => j.Category.Action == CleanAction.EmptyRecycleBin ? 0 : 1).ToList();

        foreach (var job in jobs)
        {
            var step = "Cleaning " + job.Category.Title.ToLowerInvariant();
            progress?.Report(((double)done / total, step));

            if (job.Category.Action == CleanAction.EmptyRecycleBin)
            {
                ct.ThrowIfCancellationRequested();   // emptying the bin is one Windows call that cannot be interrupted
                long size = job.Items.Sum(i => i.Size);
                var (before, _) = CleanNative.QueryRecycleBin();
                CleanNative.SHEmptyRecycleBin(IntPtr.Zero, null, CleanNative.SHERB_NOCONFIRMATION | CleanNative.SHERB_NOPROGRESSUI | CleanNative.SHERB_NOSOUND);
                var (after, _) = CleanNative.QueryRecycleBin();
                long got = Math.Max(0, before - after);
                freed += got; skipped += Math.Max(0, size - got); done += size;
                continue;
            }

            if (job.Category.Action != CleanAction.Delete) continue;
            bool recycle = recycleReview && job.Category.Safety == CleanSafety.Review;

            foreach (var item in job.Items)
            {
                ct.ThrowIfCancellationRequested();
                long got = 0;
                foreach (var p in item.Paths)
                {
                    try
                    {
                        if (recycle && (item.IsFile || item.WholeFolder))
                        {
                            var r = CleanOps.Recycle(p, item.MinAge);
                            recycled += r.Freed; files += r.Files; got += r.Freed;
                        }
                        else
                        {
                            var r = CleanOps.Delete(p, item.MinAge, ct);
                            freed += r.Freed; got += r.Freed; files += r.Files;
                            if (item.WholeFolder) CleanOps.RemoveIfEmpty(p);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }   // protected or gone: skip
                }
                skipped += Math.Max(0, item.Size - got);
                done += item.Size;
                progress?.Report(((double)done / total, step));
            }
        }
        progress?.Report((1, "All done"));
        return new CleanResult(freed, skipped, files, recycled);
    }

    // the automatic weekly clean: ONLY the safe caches that apps rebuild by themselves. It never empties the Recycle Bin and never touches Downloads.
    static readonly string[] AutoIds = { "temp", "browser", "apps", "crash" };

    public static long AutoClean(CancellationToken ct)
    {
        var ctx = new CleanScanContext { IsAdmin = false, Token = ct };
        var jobs = new List<CleanJob>();
        foreach (var step in CleanScanner.Steps.Where(s => AutoIds.Contains(s.Id)))
        {
            ct.ThrowIfCancellationRequested();
            var cat = step.Run(ctx);
            if (cat != null && cat.Items.Count > 0 && !cat.Blocked) jobs.Add(new CleanJob(cat, cat.Items.ToList()));
        }
        return jobs.Count == 0 ? 0 : Run(jobs, null, false, ct).Freed;
    }
}
