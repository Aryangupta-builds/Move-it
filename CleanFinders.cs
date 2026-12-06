using System.ComponentModel;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MoveIt;

// CLEANUP ENGINE, part 2: finders. They only LOOK (nothing here deletes).

public static class CleanCacheFinder
{
    // Chromium cache folders inside an app's folder: "Cache", "Code Cache" and "GPUCache" that sit next to each other (or a "Cache" holding "Cache_Data").
    // Matching that layout means only browser caches are picked, never an app's own data that happens to be called "cache".
    public static List<string> ChromiumCachesUnder(string root)
    {
        var found = new List<string>();
        if (!Directory.Exists(root)) return found;
        string[] names = { "Cache", "Code Cache", "GPUCache" };
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var dir in Directory.EnumerateDirectories(root, "*", options))
            {
                if (!names.Contains(Path.GetFileName(dir))) continue;
                if (found.Any(f => dir.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                var parent = Path.GetDirectoryName(dir)!;
                bool chromium = Directory.Exists(Path.Combine(parent, "Code Cache")) || Directory.Exists(Path.Combine(parent, "GPUCache")) ||
                                Directory.Exists(Path.Combine(parent, "Cache", "Cache_Data"));
                if (chromium) found.Add(dir);
            }
        }
        catch { }
        return found;
    }
}

// folders in AppData that most likely belong to apps that were uninstalled. Deliberately cautious: the name matches nothing installed, it is not a known
// Windows / tool folder, nothing in it changed for 3 months, and it is big enough to matter. Always "your call", never ticked by default.
public static class CleanLeftovers
{
    public sealed record Leftover(string Path, long Size, DateTime LastChange);

    public static readonly TimeSpan MinIdle = TimeSpan.FromDays(90);
    public const long MinSize = 50L * 1024 * 1024;

    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Packages", "Temp", "Programs", "Publishers", "Comms", "ConnectedDevicesPlatform",
        "D3DSCache", "CrashDumps", "IsolatedStorage", "VirtualStore", "PlaceholderTileLogoFolder", "Package Cache",
        "Microsoft Help", "Microsoft_Corporation", "MicrosoftEdge", "History", "Application Data",
        "NVIDIA", "NVIDIA Corporation", "AMD", "ATI", "Intel", "Realtek",
        "npm", "npm-cache", "pip", "Yarn", "NuGet", "pnpm", "pnpm-cache", "node-gyp", "Python", "Java", "Sun", "Oracle",
        "Adobe", "Google", "Mozilla", "BraveSoftware", "Opera Software", "Vivaldi", "Chromium",
        "Steam", "Discord", "Spotify", "Slack", "Code", "Battle.net", "EpicGamesLauncher", "Electronic Arts", "Ubisoft Game Launcher",
        "Riot Games", "GOG.com", "MoveIt", "Move It", "MOVE IT", "MOVE-IT", "SquirrelTemp", "Downloaded Installations", "ElevatedDiagnostics",
    };

    static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    // everything Windows knows is installed, as normalized names to match folders against
    public static HashSet<string> InstalledNames()
    {
        var names = new HashSet<string>();
        void AddName(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            var n = Norm(s);
            if (n.Length >= 3) names.Add(n);
            foreach (var word in s.Split(new[] { ' ', '.', '_', '-', '(', ')', ',' }, StringSplitOptions.RemoveEmptyEntries))
                if (Norm(word) is { Length: >= 4 } w) names.Add(w);
        }

        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (root is null) continue;
                foreach (var keyName in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(keyName);
                    AddName(keyName);
                    AddName(k?.GetValue("DisplayName") as string);
                    AddName(k?.GetValue("Publisher") as string);
                    if (k?.GetValue("InstallLocation") is string loc && loc.Length > 3) AddName(Path.GetFileName(loc.TrimEnd('\\')));
                }
            }
            catch { }
        }
        try { foreach (var dir in Directory.EnumerateDirectories(CleanEnv.L("Packages"))) AddName(Path.GetFileName(dir).Split('_')[0]); }   // Store apps: Publisher.AppName_hash
        catch { }
        foreach (var pf in new[] { CleanEnv.ProgramFiles, CleanEnv.ProgramFilesX86, CleanEnv.L("Programs") })   // anything installed straight into Program Files counts too
        {
            try { foreach (var dir in Directory.EnumerateDirectories(pf)) AddName(Path.GetFileName(dir)); }
            catch { }
        }
        return names;
    }

    public static bool BelongsToInstalled(string folderName, IReadOnlySet<string> installed)
    {
        var n = Norm(folderName);
        if (n.Length < 4) return true;   // too short to judge: never suggest it
        foreach (var name in installed)
            if ((name.Length >= 4 && n.Contains(name)) || name.Contains(n)) return true;
        return false;
    }

    static (long Size, DateTime Newest) MeasureDir(string dir, CancellationToken ct)
    {
        long size = 0; var newest = Directory.GetLastWriteTimeUtc(dir);
        var e = new FileSystemEnumerable<(long, DateTime)>(dir, (ref FileSystemEntry x) => (x.IsDirectory ? 0 : x.Length, x.LastWriteTimeUtc.UtcDateTime),
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint });
        foreach (var (len, mod) in e)
        {
            ct.ThrowIfCancellationRequested();
            size += len;
            if (mod > newest) newest = mod;
        }
        return (size, newest);
    }

    public static List<Leftover> Find(IEnumerable<string> roots, IReadOnlySet<string> installed, DateTime nowUtc, CancellationToken ct = default)
    {
        var found = new List<Leftover>();
        foreach (var root in roots)
        {
            List<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root).ToList(); }
            catch { continue; }
            foreach (var dir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(dir);
                if (name.StartsWith('.') || name.StartsWith('{') || Never.Contains(name)) continue;
                try
                {
                    if ((File.GetAttributes(dir) & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                    if (BelongsToInstalled(name, installed)) continue;
                    var (size, newest) = MeasureDir(dir, ct);
                    if (size < MinSize || nowUtc - newest < MinIdle) continue;
                    found.Add(new Leftover(dir, size, newest.ToLocalTime()));
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }
        return found.OrderByDescending(l => l.Size).ToList();
    }

    public static IEnumerable<string> DefaultRoots()
    {
        yield return CleanEnv.Local;
        yield return CleanEnv.Roaming;
        yield return Path.Combine(Path.GetDirectoryName(CleanEnv.Local) ?? CleanEnv.Local, "LocalLow");
    }
}

public sealed record CleanSteamGame(string AppId, string Name, long Size, DateTime? LastPlayed, string InstallPath);

// reads Steam's own library files. Read-only: uninstalling is left to Steam (steam://uninstall/ID).
public static class CleanSteam
{
    const string RedistributablesAppId = "228980";

    public static string? Root()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is string s && Directory.Exists(s)) return Path.GetFullPath(s.Replace('/', '\\'));
        }
        catch { }
        var d = Path.Combine(CleanEnv.ProgramFilesX86, "Steam");
        return Directory.Exists(d) ? d : null;
    }

    public static List<string> Libraries()
    {
        var root = Root();
        if (root is null) return new List<string>();
        var libs = new List<string> { root };
        try
        {
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        }
        catch { }
        return libs.Where(Directory.Exists).Select(p => Path.GetFullPath(p).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<CleanSteamGame> Games()
    {
        var list = new List<CleanSteamGame>();
        foreach (var lib in Libraries())
        {
            var apps = Path.Combine(lib, "steamapps");
            List<string> manifests;
            try { manifests = Directory.EnumerateFiles(apps, "appmanifest_*.acf").ToList(); }
            catch { continue; }
            foreach (var acf in manifests)
            {
                try
                {
                    var text = File.ReadAllText(acf);
                    string? V(string key) { var m = Regex.Match(text, "\"" + key + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase); return m.Success ? m.Groups[1].Value : null; }
                    var id = V("appid"); var name = V("name"); var dir = V("installdir");
                    if (id is null || name is null || dir is null || id == RedistributablesAppId) continue;
                    long.TryParse(V("SizeOnDisk"), out var size);
                    // a game that was installed but never opened has no LastPlayed key at all (not a zero): that means "never played"
                    DateTime? lp = long.TryParse(V("LastPlayed"), out var t) && t > 0 ? DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime : null;
                    list.Add(new CleanSteamGame(id, name, size, lp, Path.Combine(apps, "common", dir)));
                }
                catch { }
            }
        }
        return list;
    }
}

// the hibernation file (hiberfil.sys). Never deleted directly: Windows' own "powercfg /hibernate off" turns it off and removes the file.
public static class CleanHibernation
{
    public static string FilePath => Path.Combine(CleanEnv.SystemRoot, "hiberfil.sys");

    // size of hiberfil.sys, or 0 when hibernation is off. Reads the directory entry, so no admin is needed.
    public static long FileSize()
    {
        try
        {
            var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true, RecurseSubdirectories = false };
            var sizes = new FileSystemEnumerable<long>(CleanEnv.SystemRoot, (ref FileSystemEntry e) => e.Length, options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && e.FileName.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase),
            };
            foreach (var size in sizes) return size;
        }
        catch { }
        return 0;
    }

    // Windows asks for admin once. Returns false when the prompt was declined or powercfg failed.
    public static async Task<bool> SetAsync(bool on)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), on ? "/hibernate on" : "/hibernate off")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p is null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (Win32Exception) { return false; }   // the admin prompt was declined
        catch { return false; }
    }
}
