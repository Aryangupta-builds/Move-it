namespace MoveIt;

// BACKUP TO AN EXTERNAL DRIVE engine (no screen yet). Copies chosen folders to <drive>\MOVE IT Backup\<yyyy-MM-dd>\<folder>.
// Skips files in use, can resume (a file is not copied again only when its SHA-256 matches), verifies every new copy by SHA-256
// and writes the same manifest.json as BackupService, so "Restore a backup" can read it.
public static class DriveBackupEngine
{
    public sealed class Result
    {
        public int Copied, Skipped, InUse, Failed, VerifyBad; public long Bytes; public bool Complete;
        public List<string> Problems = new();
    }

    public static List<string> DefaultFolders()
    {
        var l = new List<string>();
        foreach (var f in new[] { Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos })
        { try { var p = Environment.GetFolderPath(f); if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) l.Add(p); } catch { } }
        var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(dl)) l.Add(dl);
        return l;
    }

    // total size and count first, so the screen can show a real percentage
    public static (long bytes, int files) Measure(IEnumerable<string> folders, CancellationToken ct)
    {
        long b = 0; int n = 0;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in folders)
            try { foreach (var x in new DirectoryInfo(f).EnumerateFiles("*", opt)) { ct.ThrowIfCancellationRequested(); if (BackupGuard.IsOwnBackup(f, x.FullName)) continue; b += x.Length; n++; } } catch (OperationCanceledException) { throw; } catch { }
        return (b, n);
    }

    // like Measure, for one folder, with live numbers for the scan animation: progress(bytesSoFar, filesSoFar, currentFolder)
    public static (long bytes, int files) MeasureLive(string folder, CancellationToken ct, Action<long, int, string>? progress)
    {
        long b = 0; int n = 0; long last = 0;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var x in new DirectoryInfo(folder).EnumerateFiles("*", opt))
            {
                ct.ThrowIfCancellationRequested();
                if (BackupGuard.IsOwnBackup(folder, x.FullName)) continue;   // a backup is never copied into a backup
                b += x.Length; n++;
                long now = Environment.TickCount64;
                if (progress != null && now - last > 120) { last = now; progress(b, n, x.DirectoryName ?? folder); }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        progress?.Invoke(b, n, folder);
        return (b, n);
    }

    // progress(filesDone, bytesDone, currentFile)
    public static Result Run(IEnumerable<string> folders, string driveRoot, bool resumeToday, Action<int, long, string>? progress, CancellationToken ct)
    {
        var res = new Result();
        var target = Path.Combine(driveRoot, "MOVE IT Backup", DateTime.Now.ToString("yyyy-MM-dd"));
        Directory.CreateDirectory(target);
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        int done = 0; long lastTick = 0, lastSave = Environment.TickCount64;
        var buf = new byte[1 << 20];

        // an earlier run of the same day is continued: its entries and folder names are kept
        var old = File.Exists(Path.Combine(target, BackupService.ManifestName)) ? BackupService.Load(target) : null;
        var m = old ?? new BackupManifest { Kind = "drive", StoreFolder = "", Created = DateTime.Now, Id = Path.GetFileName(target) };
        m.Version = BackupManifest.CurrentVersion; m.Complete = false; m.SourceMachine = Environment.MachineName; m.Destination = target;
        var entries = m.Entries.ToDictionary(e => e.StoredName, StringComparer.OrdinalIgnoreCase);
        void SaveManifest() { m.Entries = entries.Values.ToList(); BackupService.Save(target, m); lastSave = Environment.TickCount64; }

        // two chosen folders with the same name must not share one folder in the backup
        string FolderFor(DirectoryInfo top)
        {
            foreach (var kv in m.Roots) if (string.Equals(kv.Value, top.FullName, StringComparison.OrdinalIgnoreCase)) return kv.Key;
            var wanted = Net.CleanSegment(top.Name); var name = wanted;
            for (int i = 2; m.Roots.Keys.Contains(name, StringComparer.OrdinalIgnoreCase); i++) name = $"{wanted} ({i})";
            m.Roots[name] = top.FullName; return name;
        }

        SaveManifest();
        bool finished = false, stop = false;
        try
        {
            foreach (var root in folders)
            {
                if (stop) break;
                var top = new DirectoryInfo(root); if (!top.Exists) { res.Failed++; res.Problems.Add("Folder not found: " + root); continue; }
                var inside = BackupGuard.SourceProblem(top.FullName, target);
                if (inside != null) { res.Problems.Add(inside); continue; }
                var folder = FolderFor(top);
                var destRoot = Path.Combine(target, folder);
                List<FileInfo> files; try { files = top.EnumerateFiles("*", opt).Where(x => !BackupGuard.IsOwnBackup(top.FullName, x.FullName)).ToList(); } catch (Exception ex) { res.Failed++; res.Problems.Add(root + ": " + ex.Message); continue; }
                foreach (var fi in files)
                {
                    if (stop) break;
                    ct.ThrowIfCancellationRequested();
                    string? part = null;
                    try
                    {
                        var rel = Path.GetRelativePath(top.FullName, fi.FullName);
                        var stored = Path.Combine(folder, rel);
                        var dest = Path.Combine(destRoot, rel);
                        var modified = fi.LastWriteTimeUtc;
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        if (resumeToday && File.Exists(dest) && new FileInfo(dest).Length == fi.Length)
                        {
                            var have = BackupService.Sha(dest, ct);
                            if (have == BackupService.Sha(fi.FullName, ct))
                            {
                                entries[stored] = new BackupEntry(fi.FullName, stored, new FileInfo(dest).Length, have, modified);
                                res.Skipped++; done++; continue;
                            }
                        }
                        part = dest + ".part";
                        long size = 0; string sha;
                        using (var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
                        {
                            using (var src = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                            using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                            {
                                int k;
                                while ((k = src.Read(buf, 0, buf.Length)) > 0)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    dst.Write(buf, 0, k); hash.AppendData(buf, 0, k); size += k; res.Bytes += k;
                                    long now = Environment.TickCount64;
                                    if (progress != null && now - lastTick > 250) { lastTick = now; progress(done, res.Bytes, fi.Name); }
                                }
                                dst.Flush(true);
                            }
                            sha = Convert.ToHexString(hash.GetHashAndReset());
                        }
                        // read the copy back: a copy that differs is thrown away and never replaces an earlier good one
                        if (BackupService.Sha(part, ct) != sha) { res.VerifyBad++; res.Problems.Add("Copy did not match: " + fi.FullName); done++; continue; }
                        File.Move(part, dest, true); part = null;
                        try { File.SetLastWriteTimeUtc(dest, modified); } catch { }
                        entries[stored] = new BackupEntry(fi.FullName, stored, size, sha, modified);
                        res.Copied++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (IOException ex) when (BackupGuard.IsDiskFull(ex)) { res.Failed++; res.Problems.Add(BackupGuard.DiskFullText); stop = true; }   // no point trying the remaining files
                    catch (IOException ex) { res.InUse++; res.Problems.Add("Skipped (in use or cannot be written): " + fi.FullName + ": " + ex.Message); }
                    catch (UnauthorizedAccessException) { res.InUse++; res.Problems.Add("No access, skipped: " + fi.FullName); }
                    catch (Exception ex) { res.Failed++; res.Problems.Add(fi.FullName + ": " + ex.Message); }
                    finally { if (part != null) Net.TryDelete(part); }
                    done++;
                    if (Environment.TickCount64 - lastSave > 15000) SaveManifest();
                }
            }
            finished = !stop;   // a stopped run is never "complete"
        }
        finally
        {
            // complete only when every chosen file is in the backup and verified
            m.Complete = finished && res.Failed == 0 && res.VerifyBad == 0 && res.InUse == 0;
            res.Complete = m.Complete;
            if (finished) SaveManifest(); else { try { SaveManifest(); } catch { } }
        }
        progress?.Invoke(done, res.Bytes, "");
        return res;
    }
}
