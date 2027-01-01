using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Folder Sync ENGINE for two folders that this PC can reach (for example a shared or mapped folder).
// It is opt-in and has no background loop: the planner only reads, and Apply only runs after the caller has the user's approval.
// Phase 7.4: the two-folder versions are wrappers over the generic ones, and every side (local or the other laptop) writes through the same safe rules (see SafeFs / LocalSide).
// Deletions are never executed unless listed in `approvedDeletes`, and even then the file is moved to ".moveit-sync-trash", not erased.
public record FileSig(long Size, long MTimeTicks);
public sealed class SyncState { public Dictionary<string, FileSig> Files { get; set; } = new(); public DateTime LastSync { get; set; } }
public enum ChangeKind { New, Modified, Renamed, Deletion, Conflict }
public record SyncChange(ChangeKind Kind, string Rel, bool AToB, string? From = null, FileSig? TargetSig = null);   // TargetSig: what the file being replaced looked like when the plan was made

public sealed class SyncPlan
{
    public List<SyncChange> Copies = new();      // New / Modified / Renamed, safe to apply
    public List<SyncChange> Deletions = new();   // review queue: Rel was deleted on one side; the other side still has it
    public List<SyncChange> Conflicts = new();   // changed on both sides, or differing with no history: never overwritten automatically
    public int Unchanged;
    public Dictionary<string, FileSig> Same = new();   // identical on both sides: remembered so later deletions are detected
    public long CopyBytes;
    public int Pending => Copies.Count + Deletions.Count + Conflicts.Count;
}

public static class FolderSync
{
    static readonly TimeSpan Tol = TimeSpan.FromSeconds(2);   // FAT/exFAT store time with 2 s precision

    internal static bool SameSig(FileSig x, FileSig y) => x.Size == y.Size && Math.Abs(x.MTimeTicks - y.MTimeTicks) <= Tol.Ticks;

    // Phase 7.4: the two-folder versions below are thin wrappers over the generic ones, so a pair of local folders is planned, written, archived and
    // trashed by exactly the same code as a laptop-to-laptop sync (LocalSide: protected temp files, verified atomic replace, unique archive names, link checks).
    // They block on the async versions and are only called from a worker thread (WithStatus runs them in Task.Run).
    public static SyncPlan Plan(string a, string b, SyncState? last, bool twoWay)
    {
        using var la = new LocalSide(a); using var lb = new LocalSide(b);
        return PlanAsync(la, lb, last, twoWay, CancellationToken.None).GetAwaiter().GetResult();
    }

    public static (SyncState state, List<string> errors) Apply(string a, string b, SyncPlan plan, SyncState? last, HashSet<string>? approvedDeletes, CancellationToken ct)
    {
        using var la = new LocalSide(a); using var lb = new LocalSide(b);
        var (st, errors, _) = ApplyAsync(la, lb, plan, last, approvedDeletes, true, null, ct).GetAwaiter().GetResult();
        return (st, errors);
    }

    // ---- Generic versions (spec 20): same rules, but each side can be a local folder or the other laptop over MoveIt. ----
    public static async Task<SyncPlan> PlanAsync(ISyncSide a, ISyncSide b, SyncState? last, bool twoWay, CancellationToken ct)
    {
        var A = await a.Snapshot(ct); var B = await b.Snapshot(ct); var L = last?.Files; var plan = new SyncPlan();
        foreach (var rel in A.Keys.Union(B.Keys, StringComparer.OrdinalIgnoreCase).ToList())
        {
            ct.ThrowIfCancellationRequested();
            bool inA = A.TryGetValue(rel, out var sa), inB = B.TryGetValue(rel, out var sb), had = L != null && L.ContainsKey(rel);
            FileSig? sl = had ? L![rel] : null;
            if (inA && inB)
            {
                if (SameSig(sa!, sb!)) { plan.Unchanged++; plan.Same[rel] = sa!; continue; }
                if (sa!.Size == sb!.Size) { var ha = await a.Hash(rel, ct); if (ha != null && ha == await b.Hash(rel, ct)) { plan.Unchanged++; plan.Same[rel] = sa; continue; } }
                if (sl == null) { plan.Conflicts.Add(new(ChangeKind.Conflict, rel, true)); continue; }
                bool ca = !SameSig(sa, sl), cb = !SameSig(sb, sl);
                if (ca && cb) plan.Conflicts.Add(new(ChangeKind.Conflict, rel, true));
                else if (ca) { plan.Copies.Add(new(ChangeKind.Modified, rel, true, null, sb)); plan.CopyBytes += sa.Size; }
                else if (cb && twoWay) { plan.Copies.Add(new(ChangeKind.Modified, rel, false, null, sa)); plan.CopyBytes += sb.Size; }
                else plan.Unchanged++;
            }
            else if (inA)
            {
                if (had && twoWay) plan.Deletions.Add(new(ChangeKind.Deletion, rel, true));
                else { plan.Copies.Add(new(ChangeKind.New, rel, true)); plan.CopyBytes += sa!.Size; }
            }
            else
            {
                if (had) plan.Deletions.Add(new(ChangeKind.Deletion, rel, true));
                else if (twoWay) { plan.Copies.Add(new(ChangeKind.New, rel, false)); plan.CopyBytes += sb!.Size; }
            }
        }
        foreach (var del in plan.Deletions.ToList())
        {
            if (L == null || !L.TryGetValue(del.Rel, out var old)) continue;
            var match = plan.Copies.FirstOrDefault(c => c.Kind == ChangeKind.New && c.AToB && A.TryGetValue(c.Rel, out var s2) && SameSig(s2, old) && !B.ContainsKey(c.Rel) && B.ContainsKey(del.Rel));
            if (match == null) continue;
            plan.Deletions.Remove(del); plan.Copies.Remove(match);
            plan.Copies.Add(new(ChangeKind.Renamed, match.Rel, true, del.Rel));
        }
        return plan;
    }

    // Puts one file from a side onto the other, safely. The target is looked at right now: a name that was free is only filled if it still is free;
    // an existing file is only replaced if it is still the version the plan looked at (size and time), and then by the verified atomic swap, which
    // moves the old version into .moveit-sync-trash under `stamp` and undoes itself if the replaced bytes are not the ones that were hashed here.
    // plannedAbsent: the plan saw no file there. plannedTarget: the plan saw this file there. Neither (a conflict the person decided): the file now is the one replaced.
    static async Task CopyOne(ISyncSide from, ISyncSide to, string rel, Action<long>? onBytes, CancellationToken ct, string stamp, FileSig? plannedTarget = null, bool plannedAbsent = false)
    {
        var now = await to.Stat(rel, ct);
        WriteIntent intent;
        if (now == null)
        {
            if (plannedTarget != null) throw new IOException("This file was removed from the other folder after it was checked, so it was not copied. It will be looked at again at the next sync.");
            intent = WriteIntent.New;
        }
        else
        {
            if (plannedAbsent) throw new IOException("A file with this name appeared in the folder after it was checked, so it was not replaced. It will be looked at again at the next sync.");
            if (plannedTarget != null && !SameSig(now, plannedTarget)) throw new IOException("This file changed in the folder after it was checked, so it was not replaced. It will be looked at again at the next sync.");
            var hash = await to.Hash(rel, ct);
            if (hash == null) throw new IOException("The file that would be replaced could not be read, so it was not replaced.");
            intent = new WriteIntent(false, now, stamp, hash);
        }
        using var r = await from.OpenRead(rel, ct);
        await to.Write(rel, r.Stream, r.Size, r.MTimeTicks, r.Sha, onBytes, intent, ct);
    }

    // A replaced version is always kept: the verified swap itself moves it into .moveit-sync-trash (keepOldVersions is therefore always honoured; the parameter stays for callers).
    // Deletions only for approvedDeletes (per file), and then the file is moved to the sync trash, never erased.
    public static async Task<(SyncState state, List<string> errors, int copied)> ApplyAsync(ISyncSide a, ISyncSide b, SyncPlan plan, SyncState? last, HashSet<string>? approvedDeletes, bool keepOldVersions, Action<string, long>? progress, CancellationToken ct)
    {
        var st = new SyncState { Files = last?.Files != null ? new(last.Files, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase), LastSync = DateTime.Now };
        foreach (var x in plan.Same) st.Files[x.Key] = x.Value;
        var errors = new List<string>(); string stamp = SafeFs.UniqueStamp(); int copied = 0;
        foreach (var c in plan.Copies)
        {
            ct.ThrowIfCancellationRequested();
            ISyncSide from = c.AToB ? a : b, to = c.AToB ? b : a;
            try
            {
                progress?.Invoke(c.Rel, 0);
                bool done = false;
                if (c.Kind == ChangeKind.Renamed && c.From != null) { done = await to.Rename(c.From, c.Rel, ct); if (done) st.Files.Remove(c.From); }
                if (!done)
                {
                    bool fresh = c.Kind is ChangeKind.New or ChangeKind.Renamed;   // the plan saw nothing at the target
                    await CopyOne(from, to, c.Rel, n => progress?.Invoke(c.Rel, n), ct, stamp, fresh ? null : c.TargetSig, fresh);
                    if (c.Kind == ChangeKind.Renamed && c.From != null) st.Files.Remove(c.From);
                }
                var sig = await to.Stat(c.Rel, ct); if (sig != null) st.Files[c.Rel] = sig;
                copied++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"{c.Rel}: {ex.Message}"); if (!a.Reachable() || !b.Reachable()) { errors.Add("Connection lost. Run Sync again when the other laptop is back; finished files are kept."); break; } }
        }
        foreach (var d in plan.Deletions)
        {
            if (approvedDeletes == null || !approvedDeletes.Contains(d.Rel)) continue;
            try { await a.Trash(d.Rel, stamp, ct); await b.Trash(d.Rel, stamp, ct); st.Files.Remove(d.Rel); }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"{d.Rel}: {ex.Message}"); }
        }
        return (st, errors, copied);
    }

    // choice: source | destination | both. \"both\" keeps the destination's version next to the file as \"name (conflict copy ...).ext\", then copies the source version in.
    // The version that is replaced goes to .moveit-sync-trash through the verified swap. Returns the new signature to remember, or null if nothing changed.
    public static async Task<FileSig?> ResolveAsync(ISyncSide a, ISyncSide b, SyncChange c, string choice, CancellationToken ct)
    {
        var stamp = SafeFs.UniqueStamp();
        if (choice == "source") await CopyOne(a, b, c.Rel, null, ct, stamp);
        else if (choice == "destination") await CopyOne(b, a, c.Rel, null, ct, stamp);
        else if (choice == "both")
        {
            var dir = Path.GetDirectoryName(c.Rel.Replace('/', '\\'))?.Replace('\\', '/'); var name = Path.GetFileNameWithoutExtension(c.Rel); var ext = Path.GetExtension(c.Rel);
            var alt = (string.IsNullOrEmpty(dir) ? "" : dir + "/") + $"{name} (conflict copy {DateTime.Now:yyyyMMdd-HHmmss}){ext}";
            if (!await b.Rename(c.Rel, alt, ct)) throw new IOException("Could not keep both versions");
            await CopyOne(a, b, c.Rel, null, ct, stamp);   // the name is free now: only filled if it still is
        }
        else return null;
        return await a.Stat(c.Rel, ct);
    }

    static string StatePath(string a, string b)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(a).ToLowerInvariant() + "|" + Path.GetFullPath(b).ToLowerInvariant())))[..16];
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "sync", id + ".json");
    }
    public static SyncState? LoadState(string a, string b) { try { var p = StatePath(a, b); return File.Exists(p) ? JsonSerializer.Deserialize(File.ReadAllText(p), AppJson.Default.SyncStateInfo) : null; } catch { return null; } }
    public static void SaveState(string a, string b, SyncState s)
    { try { var p = StatePath(a, b); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p + ".tmp", JsonSerializer.Serialize(s, AppJson.Default.SyncStateInfo)); File.Move(p + ".tmp", p, true); } catch { } }
}
