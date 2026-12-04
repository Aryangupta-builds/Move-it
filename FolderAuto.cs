using System.Text.Json;

namespace MoveIt;

public sealed record AutoFolder(string Folder, string Mode, string Rules, bool IncludeSub = false, string Existing = "keep");

// Keeps chosen folders sorted in the background while MOVE IT is running (the tray keeps it running with the window closed).
// When a file arrives, it waits until the file has stopped changing, then moves it with the same rules as "Sort the files now".
public static class FolderAuto
{
    static string Store => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "auto_folders.json");
    static readonly object gate = new();
    static readonly Dictionary<string, (FileSystemWatcher W, Timer T)> live = new(StringComparer.OrdinalIgnoreCase);

    static List<AutoFolder> Load() { try { return File.Exists(Store) ? JsonSerializer.Deserialize<List<AutoFolder>>(File.ReadAllText(Store)) ?? new() : new(); } catch { return new(); } }
    static void Save(List<AutoFolder> l) { try { Directory.CreateDirectory(Path.GetDirectoryName(Store)!); File.WriteAllText(Store, JsonSerializer.Serialize(l)); } catch { } }

    public static bool IsOn(string folder) => Load().Any(a => string.Equals(a.Folder, folder, StringComparison.OrdinalIgnoreCase));

    public static void Set(string folder, string mode, string rules, bool on, OrgOptions? opt = null)
    {
        var l = Load(); l.RemoveAll(a => string.Equals(a.Folder, folder, StringComparison.OrdinalIgnoreCase));
        Stop(folder);
        if (on) { var o = opt ?? FolderOrganizer.SavedChoice(folder) ?? new OrgOptions(); var c = new AutoFolder(folder, mode, rules, o.IncludeSub, o.Existing); l.Add(c); Watch(c); }
        Save(l);
    }

    // every folder with background sorting on (for the "Folders MOVE IT keeps organized" card)
    public static List<AutoFolder> All() => Load();
    public static void TurnOff(string folder) => Set(folder, "type", "", false);

    // sort one folder right now with its saved settings (used by "Sort now" on the card); returns files moved
    public static int SortNow(AutoFolder c)
    {
        var o = new OrgOptions(c.IncludeSub, c.Existing);
        var plan = FolderOrganizer.PlanFull(c.Folder, c.Mode, c.Rules, o, out var err);
        if (err != null || plan.Moves.Count == 0) return 0;
        var ready = plan.Moves.Where(m => !Busy(m.From)).ToList();
        plan.Moves = ready;
        return FolderOrganizer.Apply(c.Folder, plan, c.Existing == "merge").moved;
    }

    public static void StartAll() { foreach (var c in Load()) if (Directory.Exists(c.Folder)) Watch(c); }

    static void Stop(string folder)
    {
        lock (gate)
            if (live.Remove(folder, out var x)) { try { x.W.EnableRaisingEvents = false; x.W.Dispose(); x.T.Dispose(); } catch { } }
    }

    static void Watch(AutoFolder c)
    {
        lock (gate)
        {
            if (live.ContainsKey(c.Folder)) return;
            Timer? timer = null;
            timer = new Timer(_ => Sweep(c, timer!), null, 3000, Timeout.Infinite);   // once at start: catches files that arrived while the app was closed
            var w = new FileSystemWatcher(c.Folder) { IncludeSubdirectories = c.IncludeSub, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            FileSystemEventHandler arm = (_, _) => { try { timer.Change(4000, Timeout.Infinite); } catch { } };   // wait 4 s after the last change
            w.Created += arm; w.Changed += arm; w.Renamed += (_, _) => arm(null!, null!);
            w.EnableRaisingEvents = true;
            live[c.Folder] = (w, timer);
        }
    }

    static bool Busy(string path) { try { using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); return false; } catch { return true; } }

    static void Sweep(AutoFolder c, Timer timer)
    {
        try
        {
            if (!Directory.Exists(c.Folder)) return;
            var plan = FolderOrganizer.PlanFull(c.Folder, c.Mode, c.Rules, new OrgOptions(c.IncludeSub, c.Existing), out var err);
            if (err != null || plan.Moves.Count == 0) return;
            var all = plan.Moves; var ready = all.Where(m => !Busy(m.From)).ToList();
            plan.Moves = ready;
            if (ready.Count > 0) { var r = FolderOrganizer.Apply(c.Folder, plan, c.Existing == "merge"); if (r.moved > 0) Toasts.Notify("Folder sorted", $"Moved {r.moved} file(s) in {Path.GetFileName(c.Folder.TrimEnd((char)92))}."); }   // journal is written too; "ask" never deletes in the background
            if (ready.Count < all.Count) timer.Change(5000, Timeout.Infinite);   // a file is still being written: try again soon
        }
        catch { }
    }
}
