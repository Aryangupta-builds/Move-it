namespace MoveIt;

// Phase 12: the small safety rules of the backup tools, pure so --selftest can check them (no screen, no disk write).
//  1. A backup never copies a backup: anything inside a "MOVE IT Backup" or "MoveIt_Backup_..." folder is left out, so choosing a folder (or a whole drive)
//     that holds the backup cannot make the copy grow into itself.
//  2. A source folder that lies inside the folder the backup is being written to is refused.
//  3. A full drive stops the run at once with one plain sentence, instead of failing every remaining file one by one.
public static class BackupGuard
{
    public const string DriveRootName = "MOVE IT Backup";
    public const string FilesBackupPrefix = "MoveIt_Backup_";

    /// true when any folder of the path is one of Move It's own backup folders
    public static bool IsOwnBackup(string fullPath)
    {
        foreach (var seg in fullPath.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            if (seg.Equals(DriveRootName, StringComparison.OrdinalIgnoreCase) || seg.StartsWith(FilesBackupPrefix, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// same, looking only below the chosen folder: a chosen folder that itself sits inside a folder with such a name is still backed up
    public static bool IsOwnBackup(string chosenFolder, string fullPath) => IsOwnBackup(Path.GetRelativePath(chosenFolder, fullPath));

    /// true when path is root itself or lies inside it (compared on whole folder names, so C:\Data2 is not inside C:\Data)
    public static bool IsUnder(string root, string path)
    {
        static string N(string x) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(x)) + Path.DirectorySeparatorChar;
        return N(path).StartsWith(N(root), StringComparison.OrdinalIgnoreCase);
    }

    /// null = fine. Otherwise the plain sentence for the person.
    public static string? SourceProblem(string sourceFolder, string backupTarget) =>
        IsUnder(backupTarget, sourceFolder) ? sourceFolder + " is inside the backup itself, so it was left out." : null;

    /// ERROR_HANDLE_DISK_FULL (39) and ERROR_DISK_FULL (112)
    public static bool IsDiskFull(Exception ex) => ex is IOException io && ((io.HResult & 0xFFFF) is 39 or 112);

    public const string DiskFullText = "The drive is full. The backup stopped. Free some space or choose another drive; files already copied are kept and checked, and running it again continues.";

    /// null = consistent (used by --selftest)
    public static string? Check()
    {
        var sep = Path.DirectorySeparatorChar;
        string R(string s) => s.Replace('/', sep);
        if (!IsOwnBackup(R(@"E:/MOVE IT Backup/2026-01-02/Docs/a.txt"))) return "the drive backup folder is not recognised";
        if (!IsOwnBackup(R(@"D:/x/MoveIt_Backup_20260102_030405/files/000001_a.txt"))) return "the files backup folder is not recognised";
        if (IsOwnBackup(R(@"D:/Documents/My Backup notes/a.txt"))) return "an ordinary folder was taken for a backup";
        if (IsOwnBackup(R(@"E:/MOVE IT Backup/Pick"), R(@"E:/MOVE IT Backup/Pick/a.txt")) || !IsOwnBackup(R(@"E:/Pick"), R(@"E:/Pick/MOVE IT Backup/old/a.txt"))) return "the chosen folder itself must not count as a backup folder";
        if (!IsUnder(R(@"C:/Data"), R(@"C:/Data/sub/x")) || IsUnder(R(@"C:/Data"), R(@"C:/Data2/x"))) return "the inside-a-folder test compares half names";
        if (SourceProblem(R(@"E:/MOVE IT Backup/2026-01-02/Docs"), R(@"E:/MOVE IT Backup/2026-01-02")) == null) return "a source inside the backup was accepted";
        if (SourceProblem(R(@"E:/Photos"), R(@"E:/MOVE IT Backup/2026-01-02")) != null) return "an ordinary source was refused";
        if (!IsDiskFull(new IOException("full", unchecked((int)0x80070070))) || IsDiskFull(new IOException("busy", unchecked((int)0x80070020)))) return "disk-full detection is wrong";
        return null;
    }
}
