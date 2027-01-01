namespace MoveIt;

// Upgrade Phase 3: runs sync groups. One run per group at a time (a person pressing "Sync now" and a watcher can never overlap), and the
// monitoring modes:  Manual = only on request.  Interval = every N minutes.  Watch = a folder watcher notices a change, waits for the folder
// to be quiet for 5 seconds, then checks. Both only work while Move It is running (it can stay in the tray); there is no background service.
// Unattended runs copy new and changed files and follow the group's saved policies. They never run the FIRST sync (that one is always
// previewed by the person), never delete without the policy allowing it, and stop when a folder is not reachable.
public static class SyncGroupRunner
{
    internal sealed class Live
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public CancellationTokenSource? Cts;
        public Timer? Interval, Debounce, Safety, Retry;
        public int Retries;
        public readonly List<FileSystemWatcher> Watchers = new();
        public string Status = "";
        public bool Running;
    }

    static readonly Dictionary<string, Live> live = new();
    static readonly object lk = new();
    public static event Action<string>? Changed;   // raised on a background thread; the UI marshals

    static Live Get(string id) { lock (lk) { if (!live.TryGetValue(id, out var l)) live[id] = l = new Live(); return l; } }
    static void Raise(string id) { try { Changed?.Invoke(id); } catch { } }

    public static string StatusOf(string id) { lock (lk) return live.TryGetValue(id, out var l) ? l.Status : ""; }
    public static bool IsRunning(string id) { lock (lk) return live.TryGetValue(id, out var l) && l.Running; }

    public sealed class Lease : IDisposable
    {
        readonly string id; readonly Live l; bool done;
        internal Lease(string id, Live l) { this.id = id; this.l = l; Ct = l.Cts!.Token; }
        public CancellationToken Ct { get; }
        public void Status(string t) { l.Status = t; Raise(id); }
        public void Dispose()
        {
            if (done) return; done = true;
            l.Running = false; var c = l.Cts; l.Cts = null; try { c?.Dispose(); } catch { }
            l.Gate.Release(); Raise(id);
        }
    }

    // null = this group is already being synced
    public static Lease? TryBegin(string id, string status)
    {
        var l = Get(id);
        if (!l.Gate.Wait(0)) return null;
        l.Cts = new CancellationTokenSource(); l.Running = true; l.Status = status; Raise(id);
        return new Lease(id, l);
    }

    public static void CancelRun(string id) { Live? l; lock (lk) live.TryGetValue(id, out l); try { l?.Cts?.Cancel(); } catch { } }

    /// true when a group that is not paused has finished its first sync and syncs by itself (regularly or by watching)
    public static bool HasAutomaticGroups() { try { return SyncGroupStore.Load().Any(g => !g.Paused && g.Baselined && g.Monitor != MonitorMode.Manual); } catch { return false; } }

    public static void StartAll() { foreach (var g in SyncGroupStore.Load()) Start(g); }

    // (Re)configures monitoring for one group from its saved settings.
    public static void Start(SyncGroup g)
    {
        StopMonitoring(g.Id);
        var l = Get(g.Id);
        if (g.Paused) { l.Status = "Paused"; Raise(g.Id); return; }
        if (!g.Baselined) { l.Status = "Waiting for the first sync"; Raise(g.Id); return; }   // the first sync is always started by the person
        if (g.Monitor == MonitorMode.Manual) { l.Status = ""; Raise(g.Id); return; }
        var id = g.Id;
        if (g.Monitor == MonitorMode.Interval)
        {
            var span = TimeSpan.FromMinutes(Math.Clamp(g.IntervalMinutes, 1, 24 * 60));
            l.Interval = new Timer(_ => _ = RunAuto(id), null, TimeSpan.FromSeconds(30), span);
        }
        else
        {
            l.Debounce = new Timer(_ => _ = RunAuto(id), null, Timeout.Infinite, Timeout.Infinite);
            l.Safety = new Timer(_ => _ = RunAuto(id), null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(30));   // a watcher can miss events when its buffer overflows
            foreach (var f in g.Folders)
            {
                try
                {
                    var w = new FileSystemWatcher(f.Path) { IncludeSubdirectories = g.IncludeSubfolders, InternalBufferSize = 64 * 1024, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
                    FileSystemEventHandler h = (_, e) => Poke(id, e.FullPath);
                    w.Created += h; w.Changed += h; w.Deleted += h;
                    w.Renamed += (_, e) => Poke(id, e.FullPath);
                    w.Error += (_, _) => Poke(id, "");   // overflow: do a full check
                    w.EnableRaisingEvents = true;
                    l.Watchers.Add(w);
                }
                catch { /* this folder cannot be watched now; the 30-minute check still covers it */ }
            }
        }
        l.Status = ""; Raise(id);
    }

    static void Poke(string id, string path)
    {
        if (path.Contains(".moveit-tmp", StringComparison.OrdinalIgnoreCase) || path.Contains(".moveit-sync-trash", StringComparison.OrdinalIgnoreCase)) return;   // our own work
        Live? l; lock (lk) live.TryGetValue(id, out l);
        try { l?.Debounce?.Change(5000, Timeout.Infinite); } catch { }
    }

    public static void StopMonitoring(string id)
    {
        Live? l; lock (lk) live.TryGetValue(id, out l); if (l == null) return;
        foreach (var w in l.Watchers) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
        l.Watchers.Clear();
        foreach (var t in new[] { l.Interval, l.Debounce, l.Safety, l.Retry }) { try { t?.Dispose(); } catch { } }
        l.Interval = l.Debounce = l.Safety = l.Retry = null;
        l.Retries = 0;
    }

    // Pause: stop watching, cancel a run in progress (files already copied stay copied and are remembered).
    public static void Pause(string id)
    {
        SyncGroupStore.Mutate(id, g => g.Paused = true);
        StopMonitoring(id); CancelRun(id);
        SyncGroupStore.Log(id, "info", "Paused");
        var g = SyncGroupStore.Find(id); if (g != null) Start(g);
    }
    public static void Resume(string id)
    {
        SyncGroupStore.Mutate(id, g => g.Paused = false);
        SyncGroupStore.Log(id, "info", "Resumed");
        var g = SyncGroupStore.Find(id); if (g != null) Start(g);
    }

    // Stop and remove: no file is touched.
    public static void Remove(string id)
    {
        StopMonitoring(id); CancelRun(id);
        SyncGroupStore.Remove(id);
        lock (lk) live.Remove(id);
        Raise(id);
    }

    static async Task RunAuto(string id)
    {
        var g = SyncGroupStore.Find(id);
        if (g == null || g.Paused || g.Monitor == MonitorMode.Manual || !g.Baselined) return;
        using var lease = TryBegin(id, "Checking…");
        if (lease == null) return;
        try
        {
            using var run = await SyncGroupEngine.Prepare(g, lease.Status, lease.Ct);
            if (run.Plan.Pending == 0 && run.State.Conflicts.Count == 0 && run.State.Deletions.Count == 0 && run.Plan.Agreed.Count == 0 && run.Plan.Forget.Count == 0)
            {
                SyncGroupStore.Mutate(id, x => { x.LastSync = DateTime.Now; x.LastResult = "Up to date"; });
                lease.Status("Up to date"); return;
            }
            var res = await SyncGroupEngine.Execute(run, SyncGroupEngine.AutoApproved(run), (t, d, n) => lease.Status($"Syncing {d} of {n}"), lease.Ct);
            lease.Status(res.Cancelled ? "Stopped" : res.Errors.Count > 0 ? $"Finished with {res.Errors.Count} problem(s)" : run.State.Conflicts.Count + run.State.Deletions.Count > 0 ? "Waiting for your decision" : "Up to date");
            if (res.Errors.Count > 0 && !res.Cancelled) ScheduleRetry(id, TimeSpan.FromMinutes(2), 5);   // a file another program had open is tried again soon
            else Get(id).Retries = 0;
        }
        catch (GroupUnavailableException ex) { lease.Status("Waiting: a folder is not available"); LogOnce(id, "Waiting: " + string.Join(", ", ex.Folders) + " is not available. Nothing was changed."); ScheduleRetry(id, TimeSpan.FromMinutes(5), 12); }   // an unplugged drive: look again every 5 minutes for an hour
        catch (OperationCanceledException) { lease.Status("Stopped"); }
        catch (Exception ex) { lease.Status("Error"); SyncGroupStore.Log(id, "error", Plain.Why(ex)); }
    }

    // A bounded follow-up: it stops after `max` tries in a row, and the regular schedule (interval or the 30-minute safety check) carries on anyway.
    static void ScheduleRetry(string id, TimeSpan after, int max)
    {
        var l = Get(id);
        if (l.Retries >= max) return;
        l.Retries++;
        try { l.Retry?.Dispose(); } catch { }
        l.Retry = new Timer(_ => _ = RunAuto(id), null, after, Timeout.InfiniteTimeSpan);
    }

    static readonly Dictionary<string, string> lastLog = new();
    static void LogOnce(string id, string text) { lock (lk) { if (lastLog.TryGetValue(id, out var t) && t == text) return; lastLog[id] = text; } SyncGroupStore.Log(id, "warn", text); }
}
