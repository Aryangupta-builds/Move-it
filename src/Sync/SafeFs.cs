using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MoveIt;

// Phase 7.4: ONE set of filesystem safety rules for every Folder Sync route (local pairs, sync groups, laptop-to-laptop, conflict resolution,
// deletion recovery, interrupted copies). LocalSide implements them once; the receiver that answers the other laptop (SyncHost) simply uses a LocalSide.

/// What a write is allowed to do. There is no "overwrite": a file is written where nothing exists (MustBeNew), or it is swapped in by the verified
/// atomic replace, which needs the version that was inspected (size + time), its content hash, and the name to archive the old version under.
public sealed record WriteIntent(bool MustBeNew, FileSig? Replaces = null, string? ArchiveStamp = null, string? ExpectHash = null)
{
    public static readonly WriteIntent New = new(true);
    public bool Valid => MustBeNew || (Replaces != null && !string.IsNullOrEmpty(ArchiveStamp) && !string.IsNullOrEmpty(ExpectHash));
}

/// The target is not what the plan looked at (a file appeared, or changed, or the archive name is taken). Nothing was replaced.
/// Reason is "exists" or "changed"; it travels to the other laptop as the reason of a refused write.
public sealed class SyncChangedException : IOException
{
    public string Reason { get; }
    public SyncChangedException(string reason, string message) : base(message) { Reason = reason; }
}

static class SafeFs
{
    // ---- archive identifiers -------------------------------------------------------------------------------------------------------------
    // The date and time for people, the FULL random GUID (122 random bits) so two operations never share an archive folder, not even by chance.
    public static string UniqueStamp() => DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N");

    // A stamp that arrives from the other laptop becomes a folder name: letters, digits and underscore only, and never empty.
    public static string CleanStamp(string? x)
    {
        var v = new string((x ?? "").Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_').Take(64).ToArray());
        return v.Length == 0 ? UniqueStamp() : v;
    }

    // ---- handle-based opening ------------------------------------------------------------------------------------------------------------
    // A path check followed by a separate open can be beaten by another program that swaps the file for a link in between. These opens ask Windows for the
    // file itself (FILE_FLAG_OPEN_REPARSE_POINT: a link is opened as a link, never followed) and then look at the attributes of the handle that is already
    // held. The answer is about the very object that will be read or written, so there is no gap left to race.
    const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    const uint CreateNewDisp = 1, OpenExistingDisp = 3;
    const uint FlagOpenReparsePoint = 0x00200000, FlagSequentialScan = 0x08000000, FlagOverlapped = 0x40000000;
    const uint AttrDirectory = 0x10, AttrReparse = 0x400;
    const uint TagSymlink = 0xA000000C, TagMountPoint = 0xA0000003;
    const int FileAttributeTagInfoClass = 9;

    [StructLayout(LayoutKind.Sequential)] struct AttrTagInfo { public uint FileAttributes; public uint ReparseTag; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, out AttrTagInfo info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileTime(SafeFileHandle h, IntPtr creation, IntPtr access, ref long lastWrite);

    static string Long(string p)
    {
        p = Path.GetFullPath(p);
        if (p.Length < 240 || p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p;
        return p.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + p[2..] : @"\\?\" + p;
    }

    static Exception Win32(int err, string path)
        => Marshal.GetExceptionForHR(unchecked((int)0x80070000 | err)) ?? new IOException("Could not open " + Path.GetFileName(path) + " (error " + err + ").");

    static string LinkMessage(string path) => "This file is a link to another place, so it was not touched: " + Path.GetFileName(path);

    // strictLeaf: ANY reparse point is refused (temporary files are always ordinary files). Otherwise only real links (symbolic links, junctions) are
    // refused, so a cloud placeholder that some other program keeps in the folder is read the normal way.
    static FileStream Open(string path, FileAccess access, FileShare share, bool create, bool async, bool sequential, bool strictLeaf)
    {
        if (!OperatingSystem.IsWindows())
        {
            var fs0 = new FileStream(path, create ? FileMode.CreateNew : FileMode.Open, access, share, 1 << 16, (async ? FileOptions.Asynchronous : FileOptions.None) | (sequential ? FileOptions.SequentialScan : FileOptions.None));
            try { SyncScan.EnsureLeafNotLink(path); } catch { fs0.Dispose(); throw; }
            return fs0;
        }
        uint acc = (access.HasFlag(FileAccess.Read) ? GenericRead : 0) | (access.HasFlag(FileAccess.Write) ? GenericWrite : 0);
        uint flags = FlagOpenReparsePoint | (async ? FlagOverlapped : 0) | (sequential ? FlagSequentialScan : 0);
        var h = CreateFileW(Long(path), acc, (uint)share, IntPtr.Zero, create ? CreateNewDisp : OpenExistingDisp, flags, IntPtr.Zero);
        if (h.IsInvalid) { int err = Marshal.GetLastWin32Error(); h.Dispose(); throw Win32(err, path); }
        try
        {
            if (!GetFileInformationByHandleEx(h, FileAttributeTagInfoClass, out var info, (uint)Marshal.SizeOf<AttrTagInfo>()))
            { int err = Marshal.GetLastWin32Error(); throw Win32(err, path); }
            if ((info.FileAttributes & AttrDirectory) != 0) throw new IOException("A folder has the name of a file here, so the file was not touched: " + Path.GetFileName(path));
            if ((info.FileAttributes & AttrReparse) != 0)
            {
                bool link = info.ReparseTag is TagSymlink or TagMountPoint;
                if (strictLeaf || link) throw new IOException(LinkMessage(path));
                // a non-link reparse point (cloud placeholder) was opened raw: open it again the ordinary way so its content can be read
                h.Dispose();
                return new FileStream(path, FileMode.Open, access, share, 1 << 16, (async ? FileOptions.Asynchronous : FileOptions.None) | (sequential ? FileOptions.SequentialScan : FileOptions.None));
            }
            return new FileStream(h, access, 1 << 16, async);
        }
        catch { h.Dispose(); throw; }
    }

    /// A new temporary file. CreateNew never follows or replaces anything: a link or any other file at that name makes it fail.
    public static FileStream CreateTemp(string tmp, bool async = true) => Open(tmp, FileAccess.Write, FileShare.None, true, async, true, true);

    /// An existing partial copy, opened exclusively and checked on the handle: a link or folder at that name is refused, and nobody can swap it while it is held.
    public static FileStream OpenPartial(string tmp, bool async = true) => Open(tmp, FileAccess.ReadWrite, FileShare.None, false, async, true, true);

    /// A synced file opened for reading; a link swapped in at the last moment is refused on the handle.
    public static FileStream OpenRead(string path, bool async = true) => Open(path, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, false, async, true, false);

    /// Sets the modification time through the handle that is still open, so the file that receives the time is the file that was written.
    public static void SetWriteTime(FileStream fs, string path, long mtimeTicks)
    {
        fs.Flush(true);
        var when = new DateTime(mtimeTicks, DateTimeKind.Utc);
        if (OperatingSystem.IsWindows())
        {
            long ft = when.ToFileTimeUtc();
            if (!SetFileTime(fs.SafeFileHandle, IntPtr.Zero, IntPtr.Zero, ref ft)) throw Win32(Marshal.GetLastWin32Error(), path);
        }
        else File.SetLastWriteTimeUtc(path, when);
    }

    /// True when the path is a symbolic link or junction (false when it is missing).
    public static bool IsLinkAt(string path)
    {
        try { return new FileInfo(path).LinkTarget != null; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }
}
