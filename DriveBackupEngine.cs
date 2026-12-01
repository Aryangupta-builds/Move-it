namespace MoveIt;

// BACKUP TO AN EXTERNAL DRIVE engine (no screen yet). Copies chosen folders to <drive>\MOVE IT Backup\<yyyy-MM-dd>\<folder>.
// Skips files in use, can resume (a file with the same size and time is not copied again), verifies by size after copying.
public static class DriveBackupEngine
{
    public sealed class Result
    {
        public int Copied, Skipped, InUse, Failed, VerifyBad; public long Bytes;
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
            try { foreach (var x in new DirectoryInfo(f).EnumerateFiles("*", opt)) { ct.ThrowIfCancellationRequested(); b += x.Length; n++; } } catch (OperationCanceledException) { throw; } catch { }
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
                ct.ThrowIfCancellationRequested(); b += x.Length; n++;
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
        int done = 0; long lastTick = 0;
        var buf = new byte[1 << 20];
        foreach (var root in folders)
        {
            var top = new DirectoryInfo(root); if (!top.Exists) continue;
            var destRoot = Path.Combine(target, Net.CleanSegment(top.Name));
            IEnumerable<FileInfo> files; try { files = top.EnumerateFiles("*", opt).ToList(); } catch { continue; }
            foreach (var fi in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var rel = Path.GetRelativePath(root, fi.FullName);
                    var dest = Path.Combine(destRoot, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (resumeToday && File.Exists(dest))
                    {
                        var d = new FileInfo(dest);
                        if (d.Length == fi.Length && Math.Abs((d.LastWriteTimeUtc - fi.LastWriteTimeUtc).TotalSeconds) < 3) { res.Skipped++; done++; continue; }
                    }
                    var part = dest + ".part";
                    try
                    {
                        using (var src = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                        using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                        {
                            int k;
                            while ((k = src.Read(buf, 0, buf.Length)) > 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                dst.Write(buf, 0, k); res.Bytes += k;
                                long now = Environment.TickCount64;
                                if (progress != null && now - lastTick > 250) { lastTick = now; progress(done, res.Bytes, fi.Name); }
                            }
                        }
                    }
                    catch (IOException) { Net.TryDelete(part); res.InUse++; res.Problems.Add("In use, skipped: " + fi.FullName); done++; continue; }
                    catch (UnauthorizedAccessException) { Net.TryDelete(part); res.InUse++; res.Problems.Add("No access, skipped: " + fi.FullName); done++; continue; }
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(part, dest);
                    try { File.SetLastWriteTimeUtc(dest, fi.LastWriteTimeUtc); } catch { }
                    if (new FileInfo(dest).Length != fi.Length) { res.VerifyBad++; res.Problems.Add("Size differs after copy: " + fi.FullName); }
                    else res.Copied++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { res.Failed++; res.Problems.Add(fi.FullName + ": " + ex.Message); }
                done++;
            }
        }
        progress?.Invoke(done, res.Bytes, "");
        return res;
    }
}
