using System.Text;

namespace MoveIt;

// Upgrade Phase 3: the engine for Folder Sync groups (two or more local folders). It reuses what the two-folder engine already proves:
// LocalSide writes a temporary file, checks the SHA-256, then replaces the target; old versions go to .moveit-sync-trash; nothing is erased.
// New here: N folders, a baseline per group, include/exclude patterns, "unreadable" detection (a folder that cannot be opened is never read as
// "everything was deleted"), a conflict policy and a deletion policy with guards. The planner only reads. Execute only runs what the plan lists.

public sealed class GroupScanResult
{
    public Dictionary<string, FileSig> Files = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Unreadable = new();   // folders (relative, "/" separated; "" = the root) that could not be listed: what is inside is UNKNOWN, not deleted
    public List<string> Temps = new();        // leftovers of an interrupted copy (full paths)
    public HashSet<string> UnknownEntries = new(StringComparer.OrdinalIgnoreCase);   // single entries (relative) that could not be inspected or were not followed (links): unknown, not deleted
    public bool RootOk;
    public bool IsUnknown(string rel) => Unreadable.Any(u => u.Length == 0 || rel.StartsWith(u + "/", StringComparison.OrdinalIgnoreCase))
        || UnknownEntries.Any(u => rel.Equals(u, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(u + "/", StringComparison.OrdinalIgnoreCase));
}

public static class GroupScan
{
    public static GroupScanResult Scan(string root, SyncFilter filter, CancellationToken ct, Action<int>? progress = null)
    {
        var r = new GroupScanResult();
        try { if (!Directory.Exists(root) || SyncScan.IsLink(root)) return r; } catch { return r; }   // a root that is a link is never read
        r.RootOk = true;
        var stack = new Stack<string>(); stack.Push("");
        int seen = 0;
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var relDir = stack.Pop();
            var full = relDir.Length == 0 ? root : Path.Combine(root, relDir.Replace('/', Path.DirectorySeparatorChar));
            List<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(full).EnumerateFileSystemInfos().ToList(); }
            catch { r.Unreadable.Add(relDir); if (relDir.Length == 0) r.RootOk = false; continue; }
            foreach (var e in entries)
            {
                try
                {
                    var rel = relDir.Length == 0 ? e.Name : relDir + "/" + e.Name;
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) { r.UnknownEntries.Add(rel); continue; }   // links and junctions are never followed (no loops, no leaving the folder); what they hide is unknown, never "deleted"
                    if ((e.Attributes & FileAttributes.Directory) != 0)
                    {
                        if (e.Name.Equals(SyncScan.Trash, StringComparison.OrdinalIgnoreCase) || Sensitive.IsBlockedDir(e.Name) || !filter.AllowsDir(rel)) continue;
                        stack.Push(rel);
                        continue;
                    }
                    if (e.Name.EndsWith(".moveit-tmp", StringComparison.OrdinalIgnoreCase) || e.Name.Contains(".moveit-part-", StringComparison.OrdinalIgnoreCase)) { r.Temps.Add(e.FullName); continue; }
                    if (Sensitive.IsBlockedFile(e.FullName) || !filter.AllowsFile(rel)) continue;
                    var fi = (FileInfo)e;
                    r.Files[rel] = new FileSig(fi.Length, fi.LastWriteTimeUtc.Ticks);
                    if ((++seen & 0x3FF) == 0) progress?.Invoke(seen);
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    // one entry could not be inspected: it is left out of this scan AND marked unknown, so its absence is never read as a deletion
                    string? nm = null; try { nm = e.Name; } catch { }
                    if (nm == null) r.Unreadable.Add(relDir); else r.UnknownEntries.Add(relDir.Length == 0 ? nm : relDir + "/" + nm);
                }
            }
        }
        progress?.Invoke(seen);
        return r;
    }
}

public sealed class GroupFolderSnap { public string Id = ""; public string Path = ""; public GroupScanResult Scan = new(); }

public sealed class GroupOp
{
    public string Rel = ""; public string? From;               // From = the old name (a rename)
    public string SourceId = ""; public List<string> TargetIds = new();
    public bool IsNew; public long Size;
    public Dictionary<string, string?> SeenHash = new();        // SHA-256 of each existing target at plan time: size and time alone cannot prove a file is still the one that was checked
    public Dictionary<string, FileSig?> Seen = new();           // what each target looked like when the plan was made (null = the file was not there)
}

public sealed class GroupPlan
{
    public List<GroupOp> Copies = new(), Renames = new();
    public List<GroupDelete> Deletes = new();
    public List<GroupConflict> Conflicts = new();
    public List<string> Skipped = new();                         // files in a folder that could not be read: not judged this time
    public Dictionary<string, FileSig> Agreed = new(StringComparer.OrdinalIgnoreCase);   // identical everywhere: remembered as the new baseline
    public HashSet<string> Forget = new(StringComparer.OrdinalIgnoreCase);               // gone everywhere, or now excluded by a pattern
    public Dictionary<string, long> BytesByTarget = new();
    public int Unchanged, LeftAlone;
    public bool DeleteNeedsApproval; public string? DeleteGuardReason;
    public long CopyBytes => BytesByTarget.Values.Sum();
    public int Actions => Copies.Count + Renames.Count;
    public int Pending => Actions + Deletes.Count + Conflicts.Count;
}

public sealed class GroupUnavailableException : Exception
{
    public List<string> Folders { get; }
    public GroupUnavailableException(List<string> folders) : base("A folder is not reachable: " + string.Join(", ", folders)) { Folders = folders; }
}

public sealed class PreparedRun : IDisposable
{
    public SyncGroup Group = new(); public SyncGroupState State = new(); public GroupPlan Plan = new();
    public Dictionary<string, LocalSide> Sides = new();
    public bool FirstRun;
    public void Dispose() { foreach (var s in Sides.Values) s.Dispose(); Sides.Clear(); }
}

public sealed class GroupRunResult
{
    public int Copied, Renamed, Trashed, Resolved;
    public List<string> Errors = new();
    public bool Cancelled, Aborted;
    public string Summary => Cancelled ? "Stopped before it finished" : Aborted ? "Stopped: a folder became unavailable" : Errors.Count > 0 ? "Finished with errors" : "Finished";
}

public static class SyncGroupRules
{
    static string N(string x) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(x)) + Path.DirectorySeparatorChar;

    // Folders that must never be synced as a whole: a drive root, the whole user profile, Windows, program and app-data folders.
    public static bool BadFolder(string p)
    {
        try
        {
            var f = N(p);
            if (string.Equals(f, N(Path.GetPathRoot(Path.GetFullPath(p))!), StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(f, N(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), StringComparison.OrdinalIgnoreCase)) return true;
            return new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonApplicationData }
                .Any(k => { var s = Environment.GetFolderPath(k); return s.Length > 0 && f.StartsWith(N(s), StringComparison.OrdinalIgnoreCase); });
        }
        catch { return true; }
    }

    /// null = fine. A folder of this group must not be the same as, inside, or around a folder of ANOTHER group: two groups would write to the same files at the same time.
    public static string? OverlapWithOtherGroups(IReadOnlyList<SyncGroupFolder> folders, string? selfId)
    {
        List<SyncGroup> others; try { others = SyncGroupStore.Load().Where(x => x.Id != selfId).ToList(); } catch { return null; }
        foreach (var f in folders)
        {
            string a; try { a = N(f.Path); } catch { continue; }
            foreach (var g in others)
                foreach (var o in g.Folders)
                {
                    string b; try { b = N(o.Path); } catch { continue; }
                    if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                        return "This folder is already used by another sync group (" + (string.IsNullOrWhiteSpace(g.Name) ? SyncGroupStore.DefaultName(g.Folders) : g.Name) + "): " + f.Path + ". Folders of different groups must not overlap.";
                }
        }
        return null;
    }

    /// null = fine. Checked by the setup page, again by Prepare (a saved group could have been edited by hand).
    public static string? Validate(IReadOnlyList<SyncGroupFolder> folders, GroupMode mode)
    {
        if (folders.Count < 2) return "Choose at least two folders.";
        if (folders.Count > 12) return "A group can have up to 12 folders.";
        var norm = new List<string>();
        foreach (var f in folders)
        {
            string n; try { n = N(f.Path); } catch { return "Not a valid folder path: " + f.Path; }
            if (BadFolder(f.Path)) return "Not allowed: " + f.Path + ". Do not choose a drive, your whole user folder, system or app folders.";
            var lp = SyncScan.LinkProblem(f.Path); if (lp != null) return lp;   // a link or junction would send the sync somewhere else
            norm.Add(n);
        }
        for (int i = 0; i < norm.Count; i++)
            for (int j = i + 1; j < norm.Count; j++)
            {
                if (string.Equals(norm[i], norm[j], StringComparison.OrdinalIgnoreCase)) return "The same folder is in the list twice: " + folders[i].Path;
                if (norm[i].StartsWith(norm[j], StringComparison.OrdinalIgnoreCase) || norm[j].StartsWith(norm[i], StringComparison.OrdinalIgnoreCase))
                    return "One folder is inside another: " + folders[i].Path + " and " + folders[j].Path + ". Syncing them would copy a folder into itself.";
            }
        if (mode == GroupMode.OneWay && folders.Count(f => f.IsSource) != 1) return "One-way needs exactly one source folder.";
        return null;
    }
}

public static class SyncGroupEngine
{
    // One name per operation: the date and time for people, the complete random GUID so two runs never share an archive folder, not even by chance.
    public static string NewStamp() => SafeFs.UniqueStamp();   // the full GUID, see SafeFs

    static string FolderLabel(SyncGroup g, string id) { var f = g.Folders.FirstOrDefault(x => x.Id == id); return f == null ? id : SyncGroupStore.FolderName(f); }

    // A file that another program holds open (sharing violation, error 32 or 33) is tried again a few times before it is reported.
    static bool Locked(Exception e) => e is IOException io && !(e is FileNotFoundException) && !(e is DirectoryNotFoundException) && ((io.HResult & 0xFFFF) is 32 or 33);

    static async Task CopyOne(ISyncSide from, ISyncSide to, string rel, CancellationToken ct, bool mustBeNew = false, FileSig? replaces = null, string? archiveStamp = null, string? expectHash = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var r = await from.OpenRead(rel, ct);
                // temp file, checksum, then replace: nothing is left half-written. Big files continue from an earlier partial copy.
                if (to is LocalSide ls) await ls.WriteResumable(rel, r.Stream, r.Size, r.MTimeTicks, r.Sha, ct, mustBeNew, replaces, archiveStamp, expectHash);
                else await to.Write(rel, r.Stream, r.Size, r.MTimeTicks, r.Sha, null, new WriteIntent(mustBeNew, replaces, archiveStamp, expectHash), ct);
                return;
            }
            catch (PartialDiscardedException) when (attempt < 3 && !ct.IsCancellationRequested)
            {
                // the mismatching partial copy is gone now: open the source again and copy the whole file in this same run
            }
            catch (Exception ex) when (attempt < 3 && Locked(ex) && !ct.IsCancellationRequested)
            {
                await Task.Delay(attempt * 700, ct);
            }
        }
    }

    public static Dictionary<string, LocalSide> OpenSides(SyncGroup g) => g.Folders.ToDictionary(f => f.Id, f => new LocalSide(f.Path));

    // ------------------------------------------------------------------ planning (reads only)
    public static async Task<PreparedRun> Prepare(SyncGroup g, Action<string>? status, CancellationToken ct)
    {
        var bad = SyncGroupRules.Validate(g.Folders, g.Mode);
        if (bad != null) throw new InvalidOperationException(bad);
        var clash = SyncGroupRules.OverlapWithOtherGroups(g.Folders, g.Id); if (clash != null) throw new InvalidOperationException(clash);
        var missing = g.Folders.Where(f => { try { return !Directory.Exists(f.Path); } catch { return true; } }).Select(f => f.Path).ToList();
        if (missing.Count > 0) throw new GroupUnavailableException(missing);   // an unplugged drive or a lost network folder is "not available", never "empty"

        var run = new PreparedRun { Group = g, FirstRun = !g.Baselined };
        try
        {
            run.State = SyncGroupStore.LoadState(g.Id);
            if (run.FirstRun) run.State.Files = new(StringComparer.OrdinalIgnoreCase);   // no baseline yet: nothing can count as deleted
            run.Sides = OpenSides(g);
            var filter = SyncFilter.For(g);
            status?.Invoke(g.Folders.Count == 1 ? "Scanning…" : $"Scanning {g.Folders.Count} folders…");
            var scans = await Task.WhenAll(g.Folders.Select(f => Task.Run(() => GroupScan.Scan(f.Path, filter, ct), ct)));
            var snaps = new List<GroupFolderSnap>();
            var unavailable = new List<string>();
            for (int i = 0; i < g.Folders.Count; i++)
            {
                if (!scans[i].RootOk) unavailable.Add(g.Folders[i].Path);
                snaps.Add(new GroupFolderSnap { Id = g.Folders[i].Id, Path = g.Folders[i].Path, Scan = scans[i] });
            }
            if (unavailable.Count > 0) throw new GroupUnavailableException(unavailable);
            CleanTemps(snaps);
            status?.Invoke("Comparing folders…");
            run.Plan = await Plan(g, snaps, run.State, (id, rel, c) => run.Sides[id].Hash(rel, c), ct);
        }
        catch { run.Dispose(); throw; }
        return run;
    }

    // a copy that was interrupted leaves "name.moveit-tmp": it is never part of a scan. A big file continues from it at the next run (WriteResumable); leftovers older than 3 days are removed.
    static void CleanTemps(IEnumerable<GroupFolderSnap> snaps)
    {
        foreach (var s in snaps)
            foreach (var t in s.Scan.Temps)
                try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(t) > TimeSpan.FromDays(3)) File.Delete(t); } catch { }
    }

    public static async Task<GroupPlan> Plan(SyncGroup g, IReadOnlyList<GroupFolderSnap> snaps, SyncGroupState state, Func<string, string, CancellationToken, Task<string?>> hash, CancellationToken ct)
    {
        var plan = new GroupPlan();
        var filter = SyncFilter.For(g);
        var L = state.Files;
        var ids = snaps.Select(s => s.Id).ToList();
        var by = snaps.ToDictionary(s => s.Id);
        bool oneWay = g.Mode == GroupMode.OneWay;
        string src = oneWay ? g.Folders.First(f => f.IsSource).Id : "";
        var targets = oneWay ? ids.Where(i => i != src).ToList() : ids;

        foreach (var k in L.Keys.ToList()) if (!filter.AllowsFile(k)) plan.Forget.Add(k);   // a pattern now leaves it out: forget it, never delete it

        var rels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in snaps) foreach (var k in s.Scan.Files.Keys) rels.Add(k);
        foreach (var k in L.Keys) if (!plan.Forget.Contains(k)) rels.Add(k);

        async Task<bool> SameVer(string ia, FileSig a, string ib, FileSig b, string rel)
        {
            if (FolderSync.SameSig(a, b)) return true;
            if (a.Size != b.Size) return false;
            var ha = await hash(ia, rel, ct); if (ha == null) return false;
            return ha == await hash(ib, rel, ct);
        }
        async Task<List<List<string>>> Cluster(List<string> members, Dictionary<string, FileSig> pres, string rel)
        {
            var groups = new List<List<string>>();
            foreach (var m in members)
            {
                List<string>? home = null;
                foreach (var gr in groups) if (await SameVer(gr[0], pres[gr[0]], m, pres[m], rel)) { home = gr; break; }
                if (home == null) groups.Add(new List<string> { m }); else home.Add(m);
            }
            return groups;
        }
        void AddCopy(string rel, string from, List<string> to, bool isNew, FileSig sig)
        {
            plan.Copies.Add(new GroupOp { Rel = rel, SourceId = from, TargetIds = to, IsNew = isNew, Size = sig.Size });
            foreach (var t in to) plan.BytesByTarget[t] = plan.BytesByTarget.GetValueOrDefault(t) + sig.Size;
        }
        void AddConflict(string rel, string kind, Dictionary<string, FileSig> pres, List<string> deleted, List<string>? stale = null)
            => plan.Conflicts.Add(new GroupConflict { Rel = rel, Kind = kind, Versions = new(pres), DeletedIn = deleted, Stale = stale ?? new() });

        foreach (var rel in rels)
        {
            ct.ThrowIfCancellationRequested();
            var pres = new Dictionary<string, FileSig>();
            foreach (var s in snaps) if (s.Scan.Files.TryGetValue(rel, out var sg)) pres[s.Id] = sg;
            // a folder we could not read cannot tell us "this file is gone": do not judge the file at all this time
            if (snaps.Any(s => !pres.ContainsKey(s.Id) && s.Scan.IsUnknown(rel))) { plan.Skipped.Add(rel); continue; }
            L.TryGetValue(rel, out var bl);
            bool Chg(string id) => bl == null ? pres.ContainsKey(id) : !pres.TryGetValue(id, out var cur) || !FolderSync.SameSig(cur, bl);

            if (!oneWay)
            {
                if (bl == null)
                {
                    var P = ids.Where(pres.ContainsKey).ToList(); if (P.Count == 0) continue;
                    var cl = await Cluster(P, pres, rel);
                    if (cl.Count > 1) { AddConflict(rel, "both-changed", pres, new()); continue; }   // different files with the same name and no history: never guess
                    var missingIn = ids.Where(i => !pres.ContainsKey(i)).ToList();
                    if (missingIn.Count == 0) { plan.Agreed[rel] = pres[P[0]]; plan.Unchanged++; }
                    else AddCopy(rel, P[0], missingIn, true, pres[P[0]]);
                    continue;
                }
                var C = ids.Where(Chg).ToList();
                if (C.Count == 0) { plan.Unchanged++; continue; }
                var del = C.Where(i => !pres.ContainsKey(i)).ToList();
                var mod = C.Where(pres.ContainsKey).ToList();
                if (mod.Count == 0)
                {
                    if (del.Count == ids.Count) { plan.Forget.Add(rel); continue; }   // deleted everywhere
                    plan.Deletes.Add(new GroupDelete { Rel = rel, DeletedIn = del, TrashIn = ids.Except(del).ToList() });
                    continue;
                }
                if (del.Count > 0) { AddConflict(rel, "delete-vs-edit", pres, del, ids.Where(i => pres.ContainsKey(i) && !Chg(i)).ToList()); continue; }   // deleted in one folder, edited in another
                var cl2 = await Cluster(mod, pres, rel);
                if (cl2.Count > 1) { AddConflict(rel, "both-changed", pres, new(), ids.Where(i => pres.ContainsKey(i) && !Chg(i)).ToList()); continue; }
                var from = mod[0]; var to = new List<string>();
                foreach (var i in ids) if (i != from && !(pres.ContainsKey(i) && await SameVer(from, pres[from], i, pres[i], rel))) to.Add(i);
                if (to.Count == 0) plan.Agreed[rel] = pres[from]; else AddCopy(rel, from, to, false, pres[from]);
            }
            else
            {
                if (pres.TryGetValue(src, out var ss))
                {
                    if (bl == null)
                    {
                        var absent = targets.Where(t => !pres.ContainsKey(t)).ToList();
                        var differ = new List<string>();
                        foreach (var t in targets.Where(pres.ContainsKey)) if (!await SameVer(src, ss, t, pres[t], rel)) differ.Add(t);
                        if (differ.Count > 0) { var v = new Dictionary<string, FileSig> { [src] = ss }; foreach (var t in differ) v[t] = pres[t]; AddConflict(rel, "both-changed", v, new()); }
                        if (absent.Count > 0) AddCopy(rel, src, absent, true, ss);
                        else if (differ.Count == 0) { plan.Agreed[rel] = ss; plan.Unchanged++; }
                    }
                    else if (!Chg(src)) { plan.Unchanged++; if (targets.Any(Chg)) plan.LeftAlone++; }   // edits made in a destination are left alone
                    else
                    {
                        var give = new List<string>(); var clash = new List<string>();
                        foreach (var t in targets)
                        {
                            if (!pres.ContainsKey(t)) give.Add(t);                                   // deleted in the destination: it gets the current source version again
                            else if (await SameVer(src, ss, t, pres[t], rel)) { }                    // already the same
                            else if (!Chg(t)) give.Add(t);                                           // untouched destination: gets the new version
                            else clash.Add(t);                                                       // edited on both sides
                        }
                        if (clash.Count > 0) { var v = new Dictionary<string, FileSig> { [src] = ss }; foreach (var t in clash) v[t] = pres[t]; AddConflict(rel, "both-changed", v, new()); }
                        if (give.Count > 0) AddCopy(rel, src, give, false, ss);
                        else if (clash.Count == 0) plan.Agreed[rel] = ss;
                    }
                }
                else if (bl != null)   // the source deleted it
                {
                    var trash = targets.Where(t => pres.ContainsKey(t) && !Chg(t)).ToList();
                    var edited = targets.Where(t => pres.ContainsKey(t) && Chg(t)).ToList();
                    if (edited.Count > 0) plan.LeftAlone++;
                    if (trash.Count > 0) plan.Deletes.Add(new GroupDelete { Rel = rel, DeletedIn = new() { src }, TrashIn = trash });
                    else if (edited.Count == 0) plan.Forget.Add(rel);
                }
                // no baseline and only in a destination: an extra file there, left alone
            }
        }

        // Rename detection: ONE file vanished from a folder and ONE new file with the same size and time appeared in that same folder.
        // Anything less clear stays what it is (a deletion to review and a new file), so a wrong guess can never lose data.
        foreach (var d in plan.Deletes.ToList())
        {
            if (d.DeletedIn.Count != 1 || !L.TryGetValue(d.Rel, out var old) || old.Size == 0) continue;
            var f = d.DeletedIn[0];
            var cands = plan.Copies.Where(c => c.IsNew && c.From == null && c.SourceId == f && by[f].Scan.Files.TryGetValue(c.Rel, out var s2) && FolderSync.SameSig(s2, old)).ToList();
            if (cands.Count != 1) continue;
            if (plan.Deletes.Count(x => x.DeletedIn.Count == 1 && x.DeletedIn[0] == f && L.TryGetValue(x.Rel, out var o2) && FolderSync.SameSig(o2, old)) != 1) continue;
            var cp = cands[0];
            if (!d.TrashIn.All(t => cp.TargetIds.Contains(t))) continue;
            plan.Deletes.Remove(d);
            plan.Renames.Add(new GroupOp { Rel = cp.Rel, From = d.Rel, SourceId = f, TargetIds = d.TrashIn.ToList(), Size = cp.Size });
            foreach (var t in d.TrashIn) { cp.TargetIds.Remove(t); plan.BytesByTarget[t] = Math.Max(0, plan.BytesByTarget.GetValueOrDefault(t) - cp.Size); }
            if (cp.TargetIds.Count == 0) plan.Copies.Remove(cp);
        }

        foreach (var op in plan.Copies)
            foreach (var t in op.TargetIds)
            {
                op.Seen[t] = by[t].Scan.Files.TryGetValue(op.Rel, out var seenSig) ? seenSig : null;
                if (op.Seen[t] != null) { try { op.SeenHash[t] = await hash(t, op.Rel, ct); } catch (Exception ex) when (ex is not OperationCanceledException) { op.SeenHash[t] = null; } }   // unreadable now: the copy to that folder is refused later, the rest of the plan is not lost
                  // only files that would be replaced: they are archived anyway
            }

        // Guards for deleting: never on a first sync (there is no baseline then), and a big batch, or a folder that suddenly looks empty, always needs a person.
        bool looksEmpty = state.Files.Count > 0 && snaps.Any(s => s.Scan.Files.Count == 0);
        bool big = plan.Deletes.Count > Math.Max(10, state.Files.Count / 4);
        plan.DeleteNeedsApproval = looksEmpty || big;
        plan.DeleteGuardReason = looksEmpty ? "One of the folders looks empty. That can mean a drive that is not connected, so deletions are not applied by themselves." : big ? "Many files were deleted at once, so they are not removed by themselves." : null;
        return plan;
    }

    /// The deletions that may run without asking: only when the group's policy says so, never on the first sync, never past a guard.
    public static HashSet<string> AutoApproved(PreparedRun r)
        => r.Group.Deletes == DeletePolicy.AutoToTrash && !r.FirstRun && r.Group.Baselined && !r.Plan.DeleteNeedsApproval
            ? new HashSet<string>(r.Plan.Deletes.Select(d => d.Rel), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ applying
    public static async Task<GroupRunResult> Execute(PreparedRun r, HashSet<string>? approvedDeletes, Action<string, int, int>? progress, CancellationToken ct)
    {
        var g = r.Group; var plan = r.Plan; var st = r.State; var sides = r.Sides; var res = new GroupRunResult();
        string stamp = NewStamp();
        approvedDeletes ??= new(StringComparer.OrdinalIgnoreCase);
        int total = plan.Copies.Count + plan.Renames.Count + plan.Conflicts.Count(c => g.Conflicts != GroupConflictPolicy.Ask), done = 0, sinceSave = 0;
        var blocked = new HashSet<string>();
        var finishedDeletes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // deletions that really went through everywhere; all others stay pending
        foreach (var kv in plan.BytesByTarget)
        {
            long free = sides[kv.Key].FreeSpace();
            if (free >= 0 && kv.Value > free) { blocked.Add(kv.Key); res.Errors.Add($"Not enough free space in {FolderLabel(g, kv.Key)}: {AppInfo.Fmt(kv.Value)} needed, {AppInfo.Fmt(free)} free. Nothing was copied there."); }
        }
        var unresolved = new List<GroupConflict>();
        try
        {
            foreach (var op in plan.Copies)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke(op.Rel, ++done, total);
                var from = sides[op.SourceId]; bool ok = true; FileSig? last = null;
                foreach (var tid in op.TargetIds)
                {
                    if (blocked.Contains(tid)) { ok = false; continue; }
                    var to = sides[tid];
                    try
                    {
                        // Look again right before writing: a file that appeared (or changed) after the scan is never replaced behind the person's back.
                        op.Seen.TryGetValue(tid, out var seen);
                        var nowSig = await to.Stat(op.Rel, ct);
                        if (nowSig != null && (seen == null || !FolderSync.SameSig(nowSig, seen))) throw new IOException("A file with this name appeared or changed in the folder after it was checked, so it was not replaced. It will be looked at again at the next sync.");
                        if (nowSig != null)
                        {
                            // the content, not only size and time, must still be the one the plan looked at
                            op.SeenHash.TryGetValue(tid, out var wantHash); var nowHash = await to.Hash(op.Rel, ct);
                            if (wantHash == null || nowHash == null || !string.Equals(wantHash, nowHash, StringComparison.OrdinalIgnoreCase)) throw new IOException("This file could not be confirmed as the version that was checked, so it was not replaced. It will be looked at again at the next sync.");
                            // no separate archive step here: the write swaps the file atomically and Windows moves the replaced version into .moveit-sync-trash in that same step
                        }
                        op.SeenHash.TryGetValue(tid, out var keepHash);
                        bool fresh = seen == null || nowSig == null;   // nothing there now: written only if it still is not there when the file is put in place
                        await CopyOne(from, to, op.Rel, ct, fresh, fresh ? null : seen, stamp, keepHash);
                        last = await to.Stat(op.Rel, ct); res.Copied++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        ok = false; res.Errors.Add($"{op.Rel} to {FolderLabel(g, tid)}: {Plain.Why(ex)}");
                        if (!to.Reachable() || !from.Reachable()) { res.Aborted = true; break; }
                    }
                }
                if (ok && last != null) st.Files[op.Rel] = last;
                if (res.Aborted) break;
                if (++sinceSave >= 50) { SyncGroupStore.SaveState(g.Id, st); sinceSave = 0; }   // a crash or a power cut loses at most the last few files' bookkeeping, and the next plan finds them equal
            }
            if (!res.Aborted)
                foreach (var op in plan.Renames)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Invoke(op.Rel, ++done, total);
                    var from = sides[op.SourceId]; bool ok = true, fallback = false; FileSig? last = null;
                    foreach (var tid in op.TargetIds)
                    {
                        if (blocked.Contains(tid)) { ok = false; continue; }
                        var to = sides[tid];
                        try
                        {
                            if (await to.Rename(op.From!, op.Rel, ct)) res.Renamed++;
                            else { await CopyOne(from, to, op.Rel, ct, true); fallback = true; res.Copied++; }   // could not rename there: copy; the old name then shows up as a deletion to review
                            last = await to.Stat(op.Rel, ct);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException) { ok = false; res.Errors.Add($"{op.From} to {op.Rel} in {FolderLabel(g, tid)}: {Plain.Why(ex)}"); }
                    }
                    if (ok && last != null) { st.Files[op.Rel] = last; if (!fallback) st.Files.Remove(op.From!); }
                }
            if (!res.Aborted)
                foreach (var d in plan.Deletes)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!approvedDeletes.Contains(d.Rel)) continue;   // never without approval
                    if (r.FirstRun) continue;                         // belt and braces: a first sync has no deletions at all
                    st.Files.TryGetValue(d.Rel, out var bl); bool clean = true;
                    foreach (var tid in d.TrashIn)
                    {
                        try
                        {
                            var cur = await sides[tid].Stat(d.Rel, ct); if (cur == null) continue;
                            if (bl != null && !FolderSync.SameSig(cur, bl)) { clean = false; res.Errors.Add($"{d.Rel}: it changed again in {FolderLabel(g, tid)}, so it was kept."); continue; }
                            await sides[tid].Trash(d.Rel, stamp, ct); res.Trashed++;   // moved to .moveit-sync-trash, not erased
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException) { clean = false; res.Errors.Add($"{d.Rel}: {Plain.Why(ex)}"); }
                    }
                    // only when every folder gave the file up is the deletion finished; otherwise the baseline stays and the deletion stays on the list
                    if (clean) { st.Files.Remove(d.Rel); finishedDeletes.Add(d.Rel); }
                }
            if (!res.Aborted)
                foreach (var c in plan.Conflicts)
                {
                    ct.ThrowIfCancellationRequested();
                    if (g.Conflicts == GroupConflictPolicy.Ask) { unresolved.Add(c); continue; }
                    progress?.Invoke(c.Rel, ++done, total);
                    // a file deleted in one folder and edited in another is never deleted by a policy: the edited version is restored
                    string choice = c.Kind == "delete-vs-edit" ? "newer" : g.Conflicts == GroupConflictPolicy.KeepBoth ? "both" : "newer";
                    try { await ResolveCore(g, st, sides, c, choice, false, stamp, ct); res.Resolved++; }
                    catch (Exception ex) when (ex is not OperationCanceledException) { unresolved.Add(c); res.Errors.Add($"{c.Rel}: {Plain.Why(ex)}"); }
                }
            else unresolved.AddRange(plan.Conflicts);
        }
        catch (OperationCanceledException) { res.Cancelled = true; unresolved = plan.Conflicts.ToList(); }

        foreach (var kv in plan.Agreed) st.Files[kv.Key] = kv.Value;
        foreach (var k in plan.Forget) st.Files.Remove(k);
        st.Conflicts = unresolved;
        st.Deletions = plan.Deletes.Where(d => !finishedDeletes.Contains(d.Rel) || r.FirstRun).ToList();
        bool complete = !res.Cancelled && !res.Aborted;
        if (complete) st.BaselineAt ??= DateTime.Now;
        SyncGroupStore.SaveState(g.Id, st);
        SyncGroupStore.Mutate(g.Id, x =>
        {
            x.LastSync = DateTime.Now; x.LastResult = res.Summary; x.LastErrors = res.Errors.Count;
            x.PendingConflicts = st.Conflicts.Count; x.PendingDeletions = st.Deletions.Count;
            if (complete) x.Baselined = true;
        });
        bool activity = res.Copied + res.Renamed + res.Trashed + res.Resolved > 0;
        if (activity || res.Errors.Count > 0 || !complete || r.FirstRun)   // a quiet "nothing to do" check is not written to the log every few minutes
        SyncGroupStore.Log(g.Id, res.Errors.Count > 0 || !complete ? "warn" : "info",
            $"{res.Summary}: {res.Copied} copied, {res.Renamed} renamed, {res.Trashed} moved to sync trash, {res.Resolved} conflicts resolved, {st.Conflicts.Count} conflicts and {st.Deletions.Count} deletions waiting, {res.Errors.Count} errors");
        foreach (var e in res.Errors.Take(20)) SyncGroupStore.Log(g.Id, "error", e);
        return res;
    }

    // ------------------------------------------------------------------ conflicts and deletions decided later by the person
    static string ConflictName(string rel, string label)
    {
        var dir = Path.GetDirectoryName(rel.Replace('/', '\\'))?.Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(rel); var ext = Path.GetExtension(rel);
        var safe = new string(label.Where(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '-' or '_').ToArray()).Trim();
        return (string.IsNullOrEmpty(dir) ? "" : dir + "/") + $"{name} (conflict copy {safe} {DateTime.Now:yyyyMMdd-HHmmss}){ext}";
    }

    // choice: "use:<folder id>" | "newer" | "both" | "delete".
    // "both" keeps the older versions next to the file as "name (conflict copy ...)" and makes the newest the file everywhere.
    // Every replaced version is first saved to .moveit-sync-trash. verify: the files are checked again first; if one changed since the plan, nothing is touched.
    static async Task ResolveCore(SyncGroup g, SyncGroupState st, Dictionary<string, LocalSide> sides, GroupConflict c, string choice, bool verify, string stamp, CancellationToken ct)
    {
        if (verify)
        {
            foreach (var kv in c.Versions) { var cur = await sides[kv.Key].Stat(c.Rel, ct); if (cur == null || !FolderSync.SameSig(cur, kv.Value)) throw new IOException("This file changed again after it was checked. Run Sync now to look at it again."); }
            foreach (var id in c.DeletedIn) if (await sides[id].Stat(c.Rel, ct) != null) throw new IOException("This file changed again after it was checked. Run Sync now to look at it again.");
        }
        var present = c.Versions.Keys.ToList();
        if (choice == "delete")
        {
            foreach (var id in present) await sides[id].Trash(c.Rel, stamp, ct);
            st.Files.Remove(c.Rel); return;
        }
        string winner = choice.StartsWith("use:") ? choice[4..] : present.OrderByDescending(i => c.Versions[i].MTimeTicks).First();
        if (g.Mode == GroupMode.OneWay)   // in a one-way group the source is never overwritten: its version is the one that is kept
        {
            var srcId = g.Folders.First(x => x.IsSource).Id;
            if (choice.StartsWith("use:") && winner != srcId) throw new InvalidOperationException("In a one-way group the source folder is never overwritten.");
            winner = srcId;
        }
        if (!c.Versions.ContainsKey(winner)) throw new InvalidOperationException("That folder has no version of this file.");
        foreach (var f in g.Folders)
        {
            if (f.Id == winner) continue;
            var to = sides[f.Id];
            if (c.Versions.TryGetValue(f.Id, out var vs))
            {
                var w = c.Versions[winner];
                if (FolderSync.SameSig(vs, w)) continue;
                if (vs.Size == w.Size) { var ha = await sides[winner].Hash(c.Rel, ct); if (ha != null && ha == await to.Hash(c.Rel, ct)) continue; }
                if (choice == "both" && !c.Stale.Contains(f.Id)) { if (!await to.Rename(c.Rel, ConflictName(c.Rel, SyncGroupStore.FolderName(f)), ct)) throw new IOException("Could not keep both versions."); }
            }
            // Whatever is in this folder now is replaced only by the verified atomic swap (which saves it in .moveit-sync-trash), and a name that is free is only filled if it is still free.
            var here = await to.Stat(c.Rel, ct); var hereHash = here == null ? null : await to.Hash(c.Rel, ct);
            if (here == null) await CopyOne(sides[winner], to, c.Rel, ct, true);
            else if (hereHash == null) throw new IOException("The file in " + SyncGroupStore.FolderName(f) + " could not be read, so it was not replaced.");
            else await CopyOne(sides[winner], to, c.Rel, ct, false, here, stamp, hereHash);
        }
        var sig = await sides[winner].Stat(c.Rel, ct); if (sig != null) st.Files[c.Rel] = sig;
    }

    public static async Task ResolveConflict(string groupId, GroupConflict c, string choice, CancellationToken ct)
    {
        var g = SyncGroupStore.Find(groupId) ?? throw new InvalidOperationException("This group no longer exists.");
        var missing = g.Folders.Where(f => !Directory.Exists(f.Path)).Select(f => f.Path).ToList();
        if (missing.Count > 0) throw new GroupUnavailableException(missing);
        var st = SyncGroupStore.LoadState(groupId); var sides = OpenSides(g);
        try
        {
            await ResolveCore(g, st, sides, c, choice, true, NewStamp(), ct);
            st.Conflicts.RemoveAll(x => string.Equals(x.Rel, c.Rel, StringComparison.OrdinalIgnoreCase));
            SyncGroupStore.SaveState(groupId, st);
            SyncGroupStore.Mutate(groupId, x => x.PendingConflicts = st.Conflicts.Count);
            SyncGroupStore.Log(groupId, "info", $"Conflict resolved ({(choice.StartsWith("use:") ? "kept the version in " + FolderLabel(g, choice[4..]) : choice == "both" ? "kept both" : choice == "delete" ? "deleted everywhere, saved in sync trash" : "kept the newest")}): {c.Rel}");
        }
        finally { foreach (var s in sides.Values) s.Dispose(); }
    }

    // Deletions the person approved later (from the review list). Each file is checked again right before it is moved to .moveit-sync-trash.
    public static async Task<(int trashed, List<string> errors)> ApplyDeletes(string groupId, IEnumerable<GroupDelete> items, CancellationToken ct)
    {
        var g = SyncGroupStore.Find(groupId) ?? throw new InvalidOperationException("This group no longer exists.");
        var missing = g.Folders.Where(f => !Directory.Exists(f.Path)).Select(f => f.Path).ToList();
        if (missing.Count > 0) throw new GroupUnavailableException(missing);
        var st = SyncGroupStore.LoadState(groupId); var sides = OpenSides(g); var errors = new List<string>(); int n = 0;
        string stamp = NewStamp();
        try
        {
            foreach (var d in items)
            {
                st.Files.TryGetValue(d.Rel, out var bl); bool clean = true;
                foreach (var tid in d.TrashIn)
                    try
                    {
                        var cur = await sides[tid].Stat(d.Rel, ct); if (cur == null) continue;
                        if (bl != null && !FolderSync.SameSig(cur, bl)) { errors.Add($"{d.Rel}: it changed again in {FolderLabel(g, tid)}, so it was kept."); clean = false; continue; }
                        await sides[tid].Trash(d.Rel, stamp, ct); n++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { clean = false; errors.Add($"{d.Rel}: {Plain.Why(ex)}"); }
                if (clean) st.Files.Remove(d.Rel);
                st.Deletions.RemoveAll(x => string.Equals(x.Rel, d.Rel, StringComparison.OrdinalIgnoreCase) && clean);
            }
        }
        finally { foreach (var s in sides.Values) s.Dispose(); SyncGroupStore.SaveState(groupId, st); SyncGroupStore.Mutate(groupId, x => x.PendingDeletions = st.Deletions.Count); }
        SyncGroupStore.Log(groupId, errors.Count > 0 ? "warn" : "info", $"Approved deletions: {n} file copies moved to sync trash, {errors.Count} problems");
        return (n, errors);
    }
}
