using System.Security.Cryptography;
using System.Text.Json;

namespace MoveIt;

// StoredName is relative to <backup folder>\<StoreFolder>. OriginalPath and Sha256 are empty only for old drive backups that have no manifest.
public record BackupEntry(string OriginalPath, string StoredName, long Size, string Sha256, DateTime? Modified = null);
public sealed class BackupManifest
{
    public const int CurrentVersion = 2;
    // The initial values describe a version 1 manifest, which did not store these fields.
    public int Version { get; set; } = 1;
    public string Kind { get; set; } = "files";                 // "files" or "drive"
    public string StoreFolder { get; set; } = "files";          // "" = the files lie directly in the backup folder (drive backup)
    public bool Complete { get; set; } = true;                  // false = interrupted, or something failed
    public string SourceMachine { get; set; } = "";
    public string Destination { get; set; } = "";
    public Dictionary<string, string> Roots { get; set; } = new();   // drive backup: folder name in the backup -> source folder
    public string Id { get; set; } = "";
    public DateTime Created { get; set; }
    public string Note { get; set; } = "Only the files listed here were backed up. This is not a full system backup.";
    public List<BackupEntry> Entries { get; set; } = new();
}
public record RestoreReport(int Restored, List<string> Failed, int AlreadyThere = 0, int KeptBoth = 0);

// One manifest format for both backup kinds. Copies are verified by SHA-256, and a restore never touches anything that is not listed.
public static class BackupService
{
    public const string ManifestName = "manifest.json";

    public static long RequiredBytes(IEnumerable<string> paths) { long n = 0; foreach (var p in paths) { try { n += new FileInfo(p).Length; } catch { } } return n; }

    public static string Sha(string p, CancellationToken ct = default)
    {
        using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 20]; int n;
        while ((n = f.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); h.AppendData(buf, 0, n); }
        return Convert.ToHexString(h.GetHashAndReset());
    }

    // written to a temporary file first, so a power cut cannot leave half a manifest
    public static void Save(string backupDir, BackupManifest m)
    {
        var to = Path.Combine(backupDir, ManifestName); var tmp = to + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(m, AppJsonIndented.Default.BackupManifestInfo));
        File.Move(tmp, to, true);
    }

    public static BackupManifest Create(string backupRoot, IEnumerable<string> existingFiles, CancellationToken ct)
    {
        var files = existingFiles.Where(File.Exists).Where(f => !BackupGuard.IsUnder(backupRoot, f)).ToList();   // a backup is never copied into itself
        long need = RequiredBytes(files), free = Net.FreeSpace(backupRoot);
        if (free >= 0 && need > free) throw new IOException($"Not enough space for the backup: needs {AppInfo.Fmt(need)}, {AppInfo.Fmt(free)} free.");
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss"); var id = stamp;
        for (int i = 2; Directory.Exists(Path.Combine(backupRoot, "MoveIt_Backup_" + id)); i++) id = stamp + "_" + i;
        var dir = Path.Combine(backupRoot, "MoveIt_Backup_" + id); var store = Path.Combine(dir, "files");
        var m = new BackupManifest { Version = BackupManifest.CurrentVersion, Complete = false, Id = id, Created = DateTime.Now, SourceMachine = Environment.MachineName, Destination = dir };
        Directory.CreateDirectory(store); int n = 0;
        try
        {
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                var name = $"{++n:D6}_{Net.CleanSegment(Path.GetFileName(f))}"; var to = Path.Combine(store, name);
                var modified = File.GetLastWriteTimeUtc(f);
                File.Copy(f, to, false);
                var h = Sha(to, ct);
                if (h != Sha(f, ct)) { File.Delete(to); throw new IOException("Backup copy did not match the original: " + Path.GetFileName(f)); }
                m.Entries.Add(new BackupEntry(f, name, new FileInfo(to).Length, h, modified));
            }
            m.Complete = true;
        }
        finally
        {
            // an interrupted backup keeps a manifest marked incomplete; a failure to write it must not hide the first error
            if (m.Complete) Save(dir, m); else { try { Save(dir, m); } catch { } }
        }
        return m;
    }

    // A backup made by the older drive backup: a date folder inside "MOVE IT Backup" with no manifest.
    public static bool IsLegacyDrive(string dir)
    {
        var d = new DirectoryInfo(dir);
        return d.Exists && !File.Exists(Path.Combine(dir, ManifestName))
            && string.Equals(d.Parent?.Name, "MOVE IT Backup", StringComparison.OrdinalIgnoreCase)
            && DateTime.TryParseExact(d.Name, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _);
    }

    public static BackupManifest? Load(string backupDir)
    {
        try
        {
            if (IsLegacyDrive(backupDir)) return LoadLegacyDrive(backupDir);
            var m = JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(backupDir, ManifestName)), AppJson.Default.BackupManifestInfo);
            return m?.Entries == null ? null : m;
        }
        catch { return null; }
    }

    static BackupManifest LoadLegacyDrive(string dir)
    {
        var m = new BackupManifest { Version = 0, Kind = "drive", StoreFolder = "", Created = Directory.GetCreationTime(dir), Destination = dir };
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opt))
            if (!f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                m.Entries.Add(new BackupEntry("", Path.GetRelativePath(dir, f.FullName), f.Length, "", f.LastWriteTimeUtc));
        return m;
    }

    // a relative path from a manifest may never leave its folder
    static string? Inside(string root, string rel)
    {
        if (string.IsNullOrEmpty(rel) || Path.IsPathRooted(rel)) return null;
        var full = Path.GetFullPath(Path.Combine(root, rel));
        return full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    static string? StoredPath(string backupDir, BackupManifest m, BackupEntry e) =>
        Inside(m.StoreFolder == "files" ? Path.Combine(backupDir, "files") : backupDir, e.StoredName);

    public static string Label(BackupEntry e) => e.OriginalPath.Length > 0 ? e.OriginalPath : e.StoredName;

    // Returns the problems found. Old drive backups have no fingerprints: only "can it be read, is the size the same" is checked for them.
    public static List<string> Verify(string backupDir, CancellationToken ct = default)
    {
        var bad = new List<string>(); var m = Load(backupDir);
        if (m == null) { bad.Add("manifest.json missing or unreadable"); return bad; }
        if (m.Version > BackupManifest.CurrentVersion) { bad.Add("Made by a newer Move It. Update Move It to restore it."); return bad; }
        foreach (var e in m.Entries)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var p = StoredPath(backupDir, m, e);
                if (p == null || !File.Exists(p)) bad.Add(Label(e) + " (missing)");
                else if (new FileInfo(p).Length != e.Size) bad.Add(Label(e) + " (damaged)");
                else if (m.Version == 0) { using var f = File.OpenRead(p); }
                else if (Sha(p, ct) != e.Sha256) bad.Add(Label(e) + " (damaged)");
            }
            catch (OperationCanceledException) { throw; }
            catch { bad.Add(Label(e) + " (unreadable)"); }
        }
        return bad;
    }

    static string FreeName(string path)
    {
        string dir = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var c = Path.Combine(dir, $"{name} (restored{(i == 1 ? "" : " " + i)}){ext}");
            if (!File.Exists(c) && !Directory.Exists(c)) return c;
        }
    }

    static bool IsSystemPath(string p) =>
        new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(f => Environment.GetFolderPath(f))
            .Any(r => r.Length > 0 && p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    // replace = false (default): a different file that is already there is kept and the backup copy gets a "(restored)" name.
    // targetFolder is required for old drive backups, which do not know where the files came from.
    // Running it again after an interruption is safe: identical files are left alone.
    public static RestoreReport Restore(string backupDir, CancellationToken ct, Action<int, string>? progress = null, bool replace = false, string? targetFolder = null)
    {
        var failed = new List<string>(); int ok = 0, same = 0, both = 0; var m = Load(backupDir);
        if (m == null) return new(0, new() { "manifest.json missing or unreadable" });
        if (m.Version > BackupManifest.CurrentVersion) return new(0, new() { "Made by a newer Move It" });
        int seen = 0;
        foreach (var e in m.Entries)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(seen++, Path.GetFileName(e.StoredName));
            string? tmp = null;
            try
            {
                var src = StoredPath(backupDir, m, e);
                if (src == null || !File.Exists(src)) { failed.Add(Label(e) + " (backup copy missing)"); continue; }
                var want = Sha(src, ct);
                if (m.Version > 0 && want != e.Sha256) { failed.Add(Label(e) + " (backup copy damaged)"); continue; }
                string? to = e.OriginalPath.Length > 0
                    ? (Path.IsPathFullyQualified(e.OriginalPath) ? Path.GetFullPath(e.OriginalPath) : null)
                    : (targetFolder == null ? null : Inside(targetFolder, e.StoredName));
                if (to == null || IsSystemPath(to)) { failed.Add(Label(e) + " (no safe place to restore to)"); continue; }
                bool exists = File.Exists(to);
                if (exists && new FileInfo(to).Length == e.Size && Sha(to, ct) == want) { same++; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                tmp = to + "." + Guid.NewGuid().ToString("N") + ".moveit-restore";
                File.Copy(src, tmp, false);
                if (Sha(tmp, ct) != want) { failed.Add(Label(e) + " (verification failed)"); continue; }
                if (exists && !replace) { File.Move(tmp, FreeName(to)); both++; }
                else File.Move(tmp, to, exists);   // a file that appeared meanwhile is never overwritten unless replace was chosen for existing files
                tmp = null; ok++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { failed.Add(Label(e) + " (" + ex.Message + ")"); }
            finally { if (tmp != null) Net.TryDelete(tmp); }
        }
        progress?.Invoke(seen, "");
        return new(ok, failed, same, both);
    }
}
