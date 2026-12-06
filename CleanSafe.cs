using System.ComponentModel;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MoveIt;

// CLEANUP ENGINE, part 1: the safety layer. Everything that measures or deletes goes through here.
// A path is only trusted when Windows says the file really lives at that path (no junction, no symlink anywhere in the path),
// and a delete uses the same open handle that was checked, so a link swapped in afterwards cannot redirect it.

public static class CleanFmt
{
    static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

    public static string Bytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        double v = bytes; int i = 0;
        while (v >= 1024 && i < Units.Length - 1) { v /= 1024; i++; }
        string n = i == 0 || v >= 100 ? v.ToString("0") : v >= 10 ? v.ToString("0.#") : v.ToString("0.##");
        return $"{n} {Units[i]}";
    }

    public static string Ago(DateTime when)
    {
        var d = DateTime.Now - when;
        if (d.TotalDays < 1) return "today";
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 14) return $"{(int)d.TotalDays} days ago";
        if (d.TotalDays < 60) return $"{(int)(d.TotalDays / 7)} weeks ago";
        if (d.TotalDays < 365) return $"{(int)(d.TotalDays / 30)} months ago";
        int y = (int)(d.TotalDays / 365);
        return y == 1 ? "a year ago" : $"{y} years ago";
    }

    public static string Files(int n) => n == 1 ? "file" : "files";
    public static string Items(int n) => n == 1 ? "item" : "items";
}

// well-known places, resolved once
public static class CleanEnv
{
    public static string Local { get; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string Roaming { get; } = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string ProgramData { get; } = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static string Windows { get; } = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public static string UserProfile { get; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string ProgramFiles { get; } = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public static string ProgramFilesX86 { get; } = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    public static string Temp { get; } = Path.GetTempPath();
    public static string SystemRoot { get; } = Path.GetPathRoot(Windows) is { Length: > 0 } r ? r : @"C:\";
    public static string Downloads { get; } = CleanNative.KnownFolder(CleanNative.DownloadsFolder) ?? Path.Combine(UserProfile, "Downloads");

    static string Join(string root, string[] parts) => Path.Combine(new[] { root }.Concat(parts).ToArray());
    public static string L(params string[] parts) => Join(Local, parts);
    public static string R(params string[] parts) => Join(Roaming, parts);
    public static string PD(params string[] parts) => Join(ProgramData, parts);
    public static string W(params string[] parts) => Join(Windows, parts);
}

public static class CleanAdmin
{
    public static bool IsElevated { get; } = Check();
    static bool Check()
    {
        try { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }
}

public static class CleanShell
{
    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    public static void Reveal(string path)
    {
        try
        {
            if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) Process.Start("explorer.exe", path);
            else if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
        }
        catch { }
    }
}

internal static class CleanNative
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    public const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]   // natural packing: this app is x64 only
    internal struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string? pTo;
        public ushort fFlags; [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string? lpszProgressTitle;
    }
    const uint FO_DELETE = 3;
    const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    // one file or folder to the Recycle Bin. When it cannot be recycled (too big, no bin on that drive) Windows does NOT delete it silently.
    public static bool SendToRecycleBin(string path)
    {
        var op = new SHFILEOPSTRUCT { wFunc = FO_DELETE, pFrom = path + "\0\0", fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    public static readonly Guid DownloadsFolder = new("374DE290-123F-4565-9164-39C4925E467B");
    public static string? KnownFolder(Guid id)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) == 0)
            { try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); } }
        }
        catch { }
        return null;
    }

    public static (long Size, long Items) QueryRecycleBin()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
        }
        catch { return (0, 0); }
    }
}

// handle-based checks that cannot be fooled by junctions or symlinks
internal static class CleanFs
{
    const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80, FILE_WRITE_ATTRIBUTES = 0x100;
    const uint SHARE_ALL = 0x1 | 0x2 | 0x4;
    const uint OPEN_EXISTING = 3;
    const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    const int FileDispositionInfo = 4, FileDispositionInfoEx = 21;
    const uint FILE_DISPOSITION_FLAG_DELETE = 0x1, FILE_DISPOSITION_FLAG_POSIX_SEMANTICS = 0x2, FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE = 0x10;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetLongPathNameW(string shortPath, StringBuilder longPath, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref uint info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref byte info, uint size);

    // opens the entry itself (never a link's target)
    static SafeFileHandle Open(string path, bool forDelete) => CreateFileW(@"\\?\" + path,
        FILE_READ_ATTRIBUTES | (forDelete ? DELETE | FILE_WRITE_ATTRIBUTES : 0), SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
        FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);

    static string? FinalPath(SafeFileHandle h)
    {
        var sb = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
        if (n == 0) return null;
        if (n > sb.Capacity)
        {
            sb = new StringBuilder((int)n + 1);
            n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n == 0 || n > sb.Capacity) return null;
        }
        var s = sb.ToString();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + s[8..];
        return s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : s;
    }

    // expands 8.3 names like PC-USE~1
    static string? LongPath(string path)
    {
        var full = Path.GetFullPath(path);
        var sb = new StringBuilder(1024);
        uint n = GetLongPathNameW(@"\\?\" + full, sb, (uint)sb.Capacity);
        if (n == 0 || n > sb.Capacity) return null;
        var s = sb.ToString();
        return s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : s;
    }

    static string Trim(string p) => p.Length > 3 ? p.TrimEnd('\\') : p;

    // the real location of the path, or null when any part of it goes through a junction / symlink / mount point (or it does not exist)
    public static string? TrustedPath(string path)
    {
        try
        {
            var expected = LongPath(path);
            if (expected is null) return null;
            using var h = Open(expected, forDelete: false);
            if (h.IsInvalid) return null;
            var real = FinalPath(h);
            if (real is null || !string.Equals(Trim(real), Trim(expected), StringComparison.OrdinalIgnoreCase)) return null;
            return (File.GetAttributes(expected) & FileAttributes.ReparsePoint) != 0 ? null : Trim(real);
        }
        catch { return null; }
    }

    public static bool IsInside(string real, string root) =>
        string.Equals(real, root, StringComparison.OrdinalIgnoreCase) ||
        real.StartsWith(root.EndsWith('\\') ? root : root + "\\", StringComparison.OrdinalIgnoreCase);

    // deletes ONE file or EMPTY folder, only if it really lives inside trustedRoot. Check and delete use the same handle. Read-only files go too.
    public static bool Delete(string path, string trustedRoot)
    {
        try
        {
            using var h = Open(Path.GetFullPath(path), forDelete: true);
            if (h.IsInvalid) return false;
            var real = FinalPath(h);
            if (real is null || !IsInside(Trim(real), trustedRoot)) return false;
            uint flags = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS | FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
            if (SetFileInformationByHandle(h, FileDispositionInfoEx, ref flags, sizeof(uint))) return true;
            byte del = 1;   // older file systems (FAT, some network drives) only know the classic call
            return SetFileInformationByHandle(h, FileDispositionInfo, ref del, 1);
        }
        catch { return false; }
    }
}

// measuring and deleting, with guard rails
internal static class CleanOps
{
    public readonly record struct DeleteResult(long Freed, int Files, int Failed);

    static EnumerationOptions Deep() => new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,   // never follow junctions / symlinks: they can point anywhere
        ReturnSpecialDirectories = false,
    };

    // ".net" folders hold the files that single-file .NET apps unpack while they run (Move It itself included): cleanup never goes inside
    static bool IsRuntimeCache(ref FileSystemEntry x) => x.IsDirectory && x.FileName.Equals(".net", StringComparison.OrdinalIgnoreCase);

    static DateTime Cutoff(TimeSpan? minAge) => minAge is { } a ? DateTime.UtcNow - a : DateTime.MaxValue;

    public static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    public static (long Bytes, int Files) Measure(string path, TimeSpan? minAge, CancellationToken ct = default)
    {
        long bytes = 0; int files = 0; var cutoff = Cutoff(minAge);
        try
        {
            if (CleanFs.TrustedPath(path) is not { } root) return (0, 0);
            if (File.Exists(root))
            {
                var fi = new FileInfo(root);
                return fi.LastWriteTimeUtc <= cutoff ? (fi.Length, 1) : (0, 0);
            }
            if (!Directory.Exists(root)) return (0, 0);
            var e = new FileSystemEnumerable<(long Len, DateTime Mod)>(root, (ref FileSystemEntry x) => (x.Length, x.LastWriteTimeUtc.UtcDateTime), Deep())
            {
                ShouldIncludePredicate = (ref FileSystemEntry x) => !x.IsDirectory,
                ShouldRecursePredicate = (ref FileSystemEntry x) => !IsRuntimeCache(ref x),
            };
            foreach (var (len, mod) in e)
            {
                ct.ThrowIfCancellationRequested();
                if (mod <= cutoff) { bytes += len; files++; }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }   // keep whatever was counted
        return (bytes, files);
    }

    // deletes a file, or the CONTENTS of a folder (the folder stays). Files in use are skipped, never forced.
    public static DeleteResult Delete(string path, TimeSpan? minAge, CancellationToken ct = default)
    {
        var cutoff = Cutoff(minAge);
        if (CleanFs.TrustedPath(path) is not { } root) return default;
        Guard(path); Guard(root);

        if (File.Exists(root))
        {
            var fi = new FileInfo(root);
            if (fi.LastWriteTimeUtc > cutoff) return default;
            long len = fi.Length;
            return CleanFs.Delete(root, root) ? new(len, 1, 0) : new(0, 0, 1);
        }
        if (!Directory.Exists(root)) return default;

        List<(string, long, DateTime)> files;
        try
        {
            files = new FileSystemEnumerable<(string, long, DateTime)>(root, (ref FileSystemEntry x) => (x.ToFullPath(), x.Length, x.LastWriteTimeUtc.UtcDateTime), Deep())
            {
                ShouldIncludePredicate = (ref FileSystemEntry x) => !x.IsDirectory,
                ShouldRecursePredicate = (ref FileSystemEntry x) => !IsRuntimeCache(ref x),
            }.ToList();
        }
        catch { return default; }

        long freed = 0; int ok = 0, failed = 0;
        foreach (var (p, len, mod) in files)
        {
            ct.ThrowIfCancellationRequested();
            if (mod > cutoff) continue;
            if (CleanFs.Delete(p, root)) { freed += len; ok++; } else failed++;
        }

        // tidy up now-empty subfolders, deepest first. Never removes the root.
        try
        {
            var dirs = new FileSystemEnumerable<string>(root, (ref FileSystemEntry x) => x.ToFullPath(), Deep())
            {
                ShouldIncludePredicate = (ref FileSystemEntry x) => x.IsDirectory && !IsRuntimeCache(ref x),
                ShouldRecursePredicate = (ref FileSystemEntry x) => !IsRuntimeCache(ref x),
            }.ToList();
            foreach (var d in dirs.OrderByDescending(dp => dp.Count(ch => ch == '\\'))) CleanFs.Delete(d, root);   // only works when the folder is empty
        }
        catch { }
        return new(freed, ok, failed);
    }

    // removes a folder once it is empty (after its contents were cleaned). Never removes protected folders.
    public static void RemoveIfEmpty(string path)
    {
        if (CleanFs.TrustedPath(path) is not { } real || !Directory.Exists(real)) return;
        try { Guard(real); } catch { return; }
        CleanFs.Delete(real, real);
    }

    // a file or a whole folder to the Recycle Bin, with the same guards as Delete
    public static DeleteResult Recycle(string path, TimeSpan? minAge)
    {
        if (CleanFs.TrustedPath(path) is not { } real) return default;
        if (Directory.Exists(real))
        {
            Guard(path); Guard(real);
            var (bytes, count) = Measure(real, null);
            return CleanNative.SendToRecycleBin(real) && !Directory.Exists(real) ? new(bytes, count, 0) : new(0, 0, 1);
        }
        if (!File.Exists(real)) return default;
        Guard(path); Guard(real);
        var fi = new FileInfo(real);
        if (fi.LastWriteTimeUtc > Cutoff(minAge)) return default;
        long len = fi.Length;
        return CleanNative.SendToRecycleBin(real) && !File.Exists(real) ? new(len, 1, 0) : new(0, 0, 1);
    }

    static readonly string[] Protected = new[]
    {
        CleanEnv.SystemRoot, CleanEnv.Windows, Path.Combine(CleanEnv.Windows, "System32"), CleanEnv.UserProfile,
        Path.GetDirectoryName(CleanEnv.UserProfile) ?? "", CleanEnv.ProgramFiles, CleanEnv.ProgramFilesX86,
        CleanEnv.ProgramData, CleanEnv.Local, CleanEnv.Roaming, CleanEnv.Downloads,
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
    }.Where(s => s.Length > 0).Select(Norm).ToArray();

    static string Norm(string p)
    {
        try { return Path.GetFullPath(p).TrimEnd('\\'); }
        catch { return p.TrimEnd('\\'); }
    }

    // last line of defence: never wipe a drive root or a top-level personal / system folder
    static void Guard(string path)
    {
        var n = Norm(path);
        if (n.Length <= 3 || Protected.Any(p => string.Equals(p, n, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Refusing to clean a protected location: {path}");
    }
}
