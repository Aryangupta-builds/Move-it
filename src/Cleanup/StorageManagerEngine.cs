using System.Runtime.InteropServices;

namespace MoveIt;

// STORAGE MANAGER engine (no screen yet). Scans a folder, finds the biggest files, old files and folder sizes,
// and deletes to the Recycle Bin by default. System folders are NEVER scanned for deleting and NEVER deleted.
public static class StorageManagerEngine
{
    public sealed record FileRow(string Path, long Size, DateTime Modified);
    public sealed record FolderRow(string Path, long Size);
    public sealed class ScanResult
    {
        public List<FileRow> Biggest = new();
        public List<FileRow> Old = new();
        public List<FolderRow> Folders = new();
        public long TotalBytes; public int FileCount, Skipped;
    }

    static readonly string[] Blocked = BuildBlocked();
    static string[] BuildBlocked()
    {
        var l = new List<string>();
        foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.System, Environment.SpecialFolder.CommonApplicationData })
        { try { var p = Environment.GetFolderPath(f); if (!string.IsNullOrEmpty(p)) l.Add(p.TrimEnd('\\')); } catch { } }
        return l.ToArray();
    }

    // true when the path is Windows / Program Files / ProgramData or inside them, or is a drive root
    public static bool IsProtected(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3) return true;   // "C:" or "C:\"
            foreach (var b in Blocked) if (full.Equals(b, StringComparison.OrdinalIgnoreCase) || full.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        catch { return true; }
    }

    public static ScanResult Scan(string root, int top, int oldDays, Action<int, long>? progress, CancellationToken ct)
    {
        var r = new ScanResult();
        var all = new List<FileRow>();
        var folderSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var opt = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var stack = new Stack<string>(); stack.Push(root);
        var cutoff = DateTime.Now.AddDays(-Math.Max(1, oldDays));
        long lastTick = 0;
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir, "*", opt)) stack.Push(sub);
                foreach (var f in Directory.EnumerateFiles(dir, "*", opt))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        long len = fi.Length; r.TotalBytes += len; r.FileCount++;
                        var row = new FileRow(f, len, fi.LastWriteTime);
                        if (len >= 1 << 20) all.Add(row);
                        if (fi.LastWriteTime < cutoff && len >= 1 << 20) r.Old.Add(row);
                        // add the size to every parent folder up to the root
                        var d = dir;
                        while (d.Length >= root.Length)
                        {
                            folderSizes[d] = folderSizes.GetValueOrDefault(d) + len;
                            var parent = Path.GetDirectoryName(d);
                            if (parent == null || parent.Length < root.Length) break;
                            d = parent;
                        }
                    }
                    catch { r.Skipped++; }
                }
            }
            catch { r.Skipped++; }
            long now = Environment.TickCount64;
            if (progress != null && now - lastTick > 300) { lastTick = now; progress(r.FileCount, r.TotalBytes); }
        }
        r.Biggest = all.OrderByDescending(x => x.Size).Take(top).ToList();
        r.Old = r.Old.OrderByDescending(x => x.Size).Take(top).ToList();
        r.Folders = folderSizes.Select(kv => new FolderRow(kv.Key, kv.Value)).OrderByDescending(x => x.Size).Take(top).ToList();
        return r;
    }

    // ---- delete ----
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]   // natural packing: this app is x64 only
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; [MarshalAs(UnmanagedType.LPWStr)] public string pFrom; [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags; [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted; public IntPtr hNameMappings; [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);
    const uint FO_DELETE = 3; const ushort FOF_SILENT = 4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    // Recycle Bin by default. permanent = true only after a clear confirm in the screen. Returns the paths that could NOT be deleted.
    public static List<string> Delete(IEnumerable<string> paths, bool permanent)
    {
        var failed = new List<string>();
        foreach (var p in paths)
        {
            if (IsProtected(p) || (!File.Exists(p) && !Directory.Exists(p))) { failed.Add(p); continue; }
            try
            {
                var op = new SHFILEOPSTRUCT { wFunc = FO_DELETE, pFrom = p + "\0\0", fFlags = (ushort)(FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | (permanent ? 0 : FOF_ALLOWUNDO | FOF_WANTNUKEWARNING)) };
                if (SHFileOperationW(ref op) != 0 || op.fAnyOperationsAborted) failed.Add(p);
            }
            catch { failed.Add(p); }
        }
        return failed;
    }
}
