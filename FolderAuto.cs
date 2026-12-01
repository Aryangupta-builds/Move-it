using System.Text.Json;

namespace MoveIt;

public sealed record AutoFolder(string Folder, string Mode, string Rules);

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

    public static void Set(string folder, string mode, string rules, bool on)
    {
        var l = Load(); l.RemoveAll(a => string.Equals(a.Folder, folder, StringComparison.OrdinalIgnoreCase));
        Stop(folder);
        if (on) { var c = new AutoFolder(folder, mode, rules); l.Add(c); Watch(c); }
        Save(l);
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
            var w = new FileSystemWatcher(c.Folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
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
            var plan = FolderOrganizer.Plan(c.Folder, c.Mode, c.Rules, out var err);
            if (err != null || plan.Count == 0) return;
            var ready = plan.Where(m => !Busy(m.From)).ToList();
            if (ready.Count > 0) FolderOrganizer.ApplyQuiet(ready);
            if (ready.Count < plan.Count) timer.Change(5000, Timeout.Infinite);   // a file is still being written: try again soon
        }
        catch { }
    }
}
