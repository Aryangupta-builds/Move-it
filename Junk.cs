namespace MoveIt;

// JUNK FILES. JunkRules: files that are of no use on a new laptop (temporary files, thumbnail caches, unfinished downloads). A migration leaves them out and tells the user how many.
// (The "Clean junk files" screen and its engine now live in JunkUi.cs, CleanScan.cs, CleanSafe.cs and CleanFinders.cs.)
public static class JunkRules
{
    public static bool Skip = true;   // Settings > "Leave junk files out of transfers"

    static readonly string[] Names = { "Thumbs.db", "ehthumbs.db", "ehthumbs_vista.db", ".DS_Store" };
    static readonly string[] Exts = { ".tmp", ".temp", ".crdownload", ".part", ".partial", ".dmp" };
    static readonly string[] Dirs = { "$RECYCLE.BIN", "__pycache__", ".Trash" };

    public static bool IsJunkFile(string path)
    {
        var n = Path.GetFileName(path);
        if (n.Length == 0) return false;
        if (n.StartsWith("~$", StringComparison.Ordinal)) return true;   // Office lock files
        foreach (var x in Names) if (n.Equals(x, StringComparison.OrdinalIgnoreCase)) return true;
        var e = Path.GetExtension(n);
        foreach (var x in Exts) if (e.Equals(x, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool IsJunkDir(string path)
    {
        var n = Path.GetFileName(path.TrimEnd('\\', '/'));
        foreach (var x in Dirs) if (n.Equals(x, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
