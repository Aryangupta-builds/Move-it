using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoveIt;

// Upgrade Phase 3: Folder Sync GROUPS. A group is two or more folders on this PC that the person chose (usually in File Explorer:
// select folders > "Sync Selected Folders") and confirmed. The older two-folder "pairs" (SyncDash.cs) are untouched and keep working.
// Nothing here runs by itself: a group is only stored after the person confirmed the setup page, and the first run is always a
// preview that never deletes anything (it only builds the starting point, "baseline").

public enum GroupMode { TwoWay = 0, OneWay = 1 }            // TwoWay: every folder is a peer. OneWay: one source folder, the others only receive.
public enum GroupConflictPolicy { Ask = 0, KeepBoth = 1, NewerWins = 2 }
public enum DeletePolicy { Ask = 0, AutoToTrash = 1 }        // AutoToTrash still asks for the first sync, for large deletions and for folders that look empty
public enum MonitorMode { Manual = 0, Interval = 1, Watch = 2 }

public sealed class SyncGroupFolder
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsSource { get; set; }   // OneWay only
}

public sealed class SyncGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<SyncGroupFolder> Folders { get; set; } = new();
    public GroupMode Mode { get; set; }
    public bool IncludeSubfolders { get; set; } = true;
    public List<string> Include { get; set; } = new();     // empty = everything that is not excluded
    public List<string> Exclude { get; set; } = new();
    public GroupConflictPolicy Conflicts { get; set; }
    public DeletePolicy Deletes { get; set; }
    public MonitorMode Monitor { get; set; }
    public int IntervalMinutes { get; set; } = 15;
    public bool Paused { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime? LastSync { get; set; }
    public string LastResult { get; set; } = "";
    public int LastErrors { get; set; }
    public int PendingConflicts { get; set; }
    public int PendingDeletions { get; set; }
    public bool Baselined { get; set; }                    // the first sync finished: only now can a deletion be told apart from "never existed"
}

// what the last run left for the person to decide. Stored next to the baseline so the management page does not have to scan again.
public sealed class GroupConflict
{
    public string Rel { get; set; } = "";
    public string Kind { get; set; } = "both-changed";     // "both-changed" | "delete-vs-edit"
    public Dictionary<string, FileSig> Versions { get; set; } = new();   // folder id -> the version found there
    public List<string> DeletedIn { get; set; } = new();
    public List<string> Stale { get; set; } = new();       // folders that still hold the old, unchanged version: replaced (after saving it in the sync trash), never kept as a "conflict copy"
}

public sealed class GroupDelete
{
    public string Rel { get; set; } = "";
    public List<string> DeletedIn { get; set; } = new();   // folders where the file was deleted
    public List<string> TrashIn { get; set; } = new();     // folders that still have it unchanged (they would lose it)
}

public sealed class SyncGroupState
{
    public Dictionary<string, FileSig> Files { get; set; } = new();   // baseline: the last version every folder agreed on
    public List<GroupConflict> Conflicts { get; set; } = new();
    public List<GroupDelete> Deletions { get; set; } = new();
    public DateTime? BaselineAt { get; set; }
}

public static class SyncGroupStore
{
    static readonly object gate = new();
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "sync", "groups");
    static string ListPath => Path.Combine(Dir, "groups.json");
    static string StatePath(string id) => Path.Combine(Dir, Safe(id) + ".state.json");
    static string LogPath(string id) => Path.Combine(Dir, Safe(id) + ".log");
    static string Safe(string id) => new string(id.Where(char.IsAsciiLetterOrDigit).ToArray());

    public static List<SyncGroup> Load()
    {
        lock (gate)
        {
            try { return File.Exists(ListPath) ? JsonSerializer.Deserialize(File.ReadAllText(ListPath), AppJson.Default.ListSyncGroup) ?? new() : new(); }
            catch { return new(); }
        }
    }

    static void SaveAll(List<SyncGroup> l)
    {
        Directory.CreateDirectory(Dir);
        var tmp = ListPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(l, AppJson.Default.ListSyncGroup));
        File.Move(tmp, ListPath, true);   // replaced in one step: a crash leaves the old list, never half a file
    }

    public static SyncGroup? Find(string id) => Load().FirstOrDefault(g => g.Id == id);

    // Change one group under the lock and save. false when the group no longer exists.
    public static bool Mutate(string id, Action<SyncGroup> change)
    {
        lock (gate)
        {
            try
            {
                var l = Load(); var g = l.FirstOrDefault(x => x.Id == id); if (g == null) return false;
                change(g); SaveAll(l); return true;
            }
            catch { return false; }
        }
    }

    public static SyncGroup Add(SyncGroup g)
    {
        lock (gate)
        {
            if (g.Id.Length == 0) g.Id = Guid.NewGuid().ToString("N");
            foreach (var f in g.Folders) if (f.Id.Length == 0) f.Id = Guid.NewGuid().ToString("N")[..8];
            var l = Load(); l.Add(g); SaveAll(l); return g;
        }
    }

    // Stops tracking the group. The files in the folders are NOT touched (a ".moveit-sync-trash" folder inside a synced folder stays there).
    public static void Remove(string id)
    {
        lock (gate)
        {
            try { var l = Load(); l.RemoveAll(x => x.Id == id); SaveAll(l); } catch { }
            foreach (var p in new[] { StatePath(id), LogPath(id) }) { try { File.Delete(p); } catch { } }
        }
    }

    public static SyncGroupState LoadState(string id)
    {
        lock (gate)
        {
            try
            {
                var s = File.Exists(StatePath(id)) ? JsonSerializer.Deserialize(File.ReadAllText(StatePath(id)), AppJson.Default.SyncGroupStateInfo) : null;
                s ??= new();
                s.Files = new Dictionary<string, FileSig>(s.Files ?? new(), StringComparer.OrdinalIgnoreCase);   // JSON gives a case-sensitive dictionary
                s.Conflicts ??= new(); s.Deletions ??= new();
                return s;
            }
            catch { return new SyncGroupState { Files = new(StringComparer.OrdinalIgnoreCase) }; }
        }
    }

    public static void SaveState(string id, SyncGroupState s)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var tmp = StatePath(id) + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(s, AppJson.Default.SyncGroupStateInfo));
                File.Move(tmp, StatePath(id), true);
            }
            catch { }
        }
    }

    // ---- recent activity: one text line per event, newest last, capped, readable without Move It ----
    const int MaxLines = 400;
    public static void Log(string id, string level /* info | warn | error */, string text)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}|{level}|{text.Replace('\r', ' ').Replace('\n', ' ')}";
                var p = LogPath(id);
                File.AppendAllText(p, line + "\n", Encoding.UTF8);
                if (new FileInfo(p).Length > 256 * 1024)   // keep the newest lines
                {
                    var all = File.ReadAllLines(p, Encoding.UTF8);
                    if (all.Length > MaxLines) File.WriteAllLines(p, all.Skip(all.Length - MaxLines), Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    public record Activity(DateTime When, string Level, string Text);
    public static List<Activity> Recent(string id, int count)
    {
        lock (gate)
        {
            var res = new List<Activity>();
            try
            {
                if (!File.Exists(LogPath(id))) return res;
                foreach (var line in File.ReadLines(LogPath(id), Encoding.UTF8).Reverse().Take(count))
                {
                    var parts = line.Split('|', 3);
                    if (parts.Length == 3 && DateTime.TryParse(parts[0], out var t)) res.Add(new Activity(t, parts[1], parts[2]));
                }
            }
            catch { }
            return res;   // newest first
        }
    }

    public static string FolderName(SyncGroupFolder f)
    {
        var n = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(f.Path));
        return string.IsNullOrEmpty(n) ? f.Path : n;
    }
    public static string DefaultName(IEnumerable<SyncGroupFolder> folders) => string.Join(", ", folders.Select(FolderName).Take(4)) + (folders.Count() > 4 ? ", …" : "");
}

// Include / exclude patterns and the subfolder switch. One filter is used by every scan of a group, so all folders see the same files.
//   "*.tmp"          a file or folder NAME at any depth ("*" = any characters, "?" = one character)
//   "node_modules"   a folder name: everything inside is skipped too
//   "docs/drafts"    a path from the top of the synced folder (a "/" in the pattern anchors it there); everything inside is skipped too
// Lines starting with # and empty lines are ignored.
public sealed class SyncFilter
{
    sealed record Pat(Regex Re, bool Anchored);
    readonly List<Pat> inc = new(), exc = new();
    readonly bool sub;
    public SyncFilter(bool includeSubfolders, IEnumerable<string>? include, IEnumerable<string>? exclude)
    {
        sub = includeSubfolders;
        foreach (var s in Clean(include)) inc.Add(Make(s));
        foreach (var s in Clean(exclude)) exc.Add(Make(s));
    }
    public static SyncFilter For(SyncGroup g) => new(g.IncludeSubfolders, g.Include, g.Exclude);

    public static List<string> Clean(IEnumerable<string>? lines) =>
        (lines ?? Array.Empty<string>()).Select(l => l.Trim().Replace('\\', '/').Trim('/')).Where(l => l.Length > 0 && l.Length <= 200 && !l.StartsWith('#')).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();

    static Pat Make(string glob)
    {
        var sb = new StringBuilder("^");
        for (int i = 0; i < glob.Length; i++)
        {
            char c = glob[i];
            if (c == '*') { if (i + 1 < glob.Length && glob[i + 1] == '*') { sb.Append(".*"); i++; } else sb.Append("[^/]*"); }
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append('$');
        return new Pat(new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)), glob.Contains('/'));
    }

    static bool Hit(Pat p, string[] segs, string rel)
    {
        try
        {
            if (!p.Anchored) return segs.Any(s => p.Re.IsMatch(s));
            // anchored: the whole path or any folder prefix of it
            var acc = "";
            for (int i = 0; i < segs.Length; i++) { acc = i == 0 ? segs[0] : acc + "/" + segs[i]; if (p.Re.IsMatch(acc)) return true; }
            return false;
        }
        catch (RegexMatchTimeoutException) { return false; }
    }

    public bool AllowsFile(string rel)
    {
        var segs = rel.Split('/');
        if (!sub && segs.Length > 1) return false;
        if (exc.Any(p => Hit(p, segs, rel))) return false;
        return inc.Count == 0 || inc.Any(p => Hit(p, segs, rel));
    }

    // a folder is entered unless it is excluded (include patterns never stop a scan from looking inside a folder)
    public bool AllowsDir(string rel)
    {
        if (!sub) return false;
        var segs = rel.Split('/');
        return !exc.Any(p => Hit(p, segs, rel));
    }

    /// null = valid. Used by the setup page so a bad pattern is explained instead of silently ignored.
    public static string? Validate(IEnumerable<string> lines)
    {
        foreach (var l in lines)
        {
            var t = l.Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            if (t.Length > 200) return "A pattern is longer than 200 characters.";
            if (t.Contains(':') || t.Contains("..")) return "Patterns are written relative to the folder: no drive letters and no \"..\".";
        }
        return null;
    }
}
