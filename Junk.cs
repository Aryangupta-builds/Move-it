namespace MoveIt;

// JUNK FILES. Two jobs:
// 1) JunkRules: files that are of no use on a new laptop (temporary files, thumbnail caches, unfinished downloads). A migration leaves them out and tells the user how many.
// 2) JunkCleaner: Settings > "Clean junk files". Frees space on THIS laptop. Only well-known temporary places of the signed-in user, never documents, photos or downloads.
public static class JunkRules
{
    public static bool Skip = true;   // Settings > "Leave junk files out of transfers"

    static readonly string[] Names = { "Thumbs.db", "ehthumbs.db", "ehthumbs_vista.db", ".DS_Store" };
    static readonly string[] Exts = { ".tmp", ".temp", ".crdownload", ".part", ".partial", ".dmp" };
    static readonly string[] Dirs = { "$RECYCLE.BIN", "__pycache__", ".Trash" };

    public static bool IsJunkFile(string path)
    {
        var n = Path.GetFileName(path);
        if (n.Length == 0) return false;
        if (n.StartsWith("~$", StringComparison.Ordinal)) return true;   // Office lock files
        foreach (var x in Names) if (n.Equals(x, StringComparison.OrdinalIgnoreCase)) return true;
        var e = Path.GetExtension(n);
        foreach (var x in Exts) if (e.Equals(x, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool IsJunkDir(string path)
    {
        var n = Path.GetFileName(path.TrimEnd('\\', '/'));
        foreach (var x in Dirs) if (n.Equals(x, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

public sealed class JunkGroup
{
    public string Name = "", Note = "";
    public List<string> Roots = new();
    public Func<FileInfo, bool> Filter = _ => true;
    public bool Default = true;
    public long Bytes; public int Count; public List<string> Files = new();
}

public static class JunkCleaner
{
    static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static List<JunkGroup> Groups()
    {
        string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var oldDay = DateTime.Now.AddDays(-1);
        return new List<JunkGroup>
        {
            new JunkGroup { Name = "Temporary files", Note = "Left behind by apps and installers. Files used in the last day are kept.",
                Roots = { Path.GetTempPath() }, Filter = f => f.LastWriteTime < oldDay },
            new JunkGroup { Name = "Browser cache (Edge and Chrome)", Note = "Websites open a little slower once. Passwords, bookmarks and logins are not touched. Close the browser first.",
                Roots = { Path.Combine(Local, "Microsoft", "Edge", "User Data", "Default", "Cache"), Path.Combine(Local, "Microsoft", "Edge", "User Data", "Default", "Code Cache"),
                          Path.Combine(Local, "Google", "Chrome", "User Data", "Default", "Cache"), Path.Combine(Local, "Google", "Chrome", "User Data", "Default", "Code Cache") } },
            new JunkGroup { Name = "Internet cache", Note = "Old web content that Windows keeps.", Roots = { Path.Combine(Local, "Microsoft", "Windows", "INetCache") } },
            new JunkGroup { Name = "Picture previews (thumbnail cache)", Note = "Windows makes them again when needed.",
                Roots = { Path.Combine(Local, "Microsoft", "Windows", "Explorer") }, Filter = f => f.Name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) || f.Name.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase) },
            new JunkGroup { Name = "Crash reports", Note = "Memory dumps that crashed apps left on this laptop.", Roots = { Path.Combine(Local, "CrashDumps") } },
            new JunkGroup { Name = "Unfinished downloads", Note = "Broken or stopped downloads in your Downloads folder, older than a day. Not ticked by default: check that no download is running.",
                Roots = { Path.Combine(prof, "Downloads") }, Default = false, Filter = f => f.LastWriteTime < oldDay && JunkRules.IsJunkFile(f.FullName) },
        };
    }

    static List<FileInfo> Walk(string root, CancellationToken ct)
    {
        var l = new List<FileInfo>();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return l;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        try { foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opt)) { ct.ThrowIfCancellationRequested(); l.Add(f); } }
        catch (OperationCanceledException) { throw; }
        catch { }
        return l;
    }

    public static void Scan(JunkGroup g, CancellationToken ct)
    {
        g.Bytes = 0; g.Count = 0; g.Files.Clear();
        foreach (var root in g.Roots)
            foreach (var f in Walk(root, ct))
            {
                try { if (!g.Filter(f)) continue; g.Bytes += f.Length; g.Count++; g.Files.Add(f.FullName); } catch { }
            }
    }

    // deletes what the last Scan found; files that are in use are skipped (returned as "failed")
    public static (int deleted, int failed, long freed) Clean(JunkGroup g, CancellationToken ct)
    {
        int ok = 0, bad = 0; long freed = 0;
        foreach (var p in g.Files)
        {
            ct.ThrowIfCancellationRequested();
            try { var fi = new FileInfo(p); long len = fi.Length; fi.Delete(); ok++; freed += len; } catch { bad++; }
        }
        return (ok, bad, freed);
    }
}
