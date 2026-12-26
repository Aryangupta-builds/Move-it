using System.Text.RegularExpressions;

namespace MoveIt;

// PHASE 11: the rules of a laptop-to-laptop migration, as plain logic with no screen code.
// Everything here only READS the old laptop. Nothing is changed or deleted here.

// ---------- which Windows is it (Win10 / Win11), for the four directions 10->10, 11->11, 10->11, 11->10 ----------
public enum WinGen { Unknown, TooOld, Win10, Win11 }

public static class OsInfo
{
    // Environment.OSVersion.VersionString looks like "Microsoft Windows NT 10.0.22631.0" (this is also what the other laptop reports).
    public static (int Major, int Build) Parse(string? s)
    {
        var m = Regex.Match(s ?? "", @"(\d+)\.(\d+)\.(\d+)");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[3].Value)) : (0, 0);
    }

    public static WinGen Gen(string? s)
    {
        var (major, build) = Parse(s);
        if (major == 0) return WinGen.Unknown;
        if (major < 10) return WinGen.TooOld;
        if (major > 10 || build >= 22000) return WinGen.Win11;
        return build >= 10240 ? WinGen.Win10 : WinGen.TooOld;
    }

    public static string Name(string? s)
    {
        var g = Gen(s); var (_, build) = Parse(s);
        return g switch { WinGen.Win11 => $"Windows 11 (build {build})", WinGen.Win10 => $"Windows 10 (build {build})", WinGen.TooOld => "an old Windows version", _ => "an unknown Windows version" };
    }

    // ok = false means: do not migrate. note is one line for the summary.
    public static (bool Ok, string Note) Compatible(string? from, string? to)
    {
        var a = Gen(from); var b = Gen(to);
        if (a == WinGen.TooOld || b == WinGen.TooOld) return (false, "Move It migration needs Windows 10 or Windows 11 on both laptops.");
        if (b == WinGen.Unknown) return (true, "The Windows version of the other laptop is not known (it runs an older Move It). Only your own data is moved, so this is normally fine.");
        if (a == WinGen.Unknown) return (true, "");
        if (a == b) return (true, $"{Name(from)} to {Name(to)}: supported. Only your own data moves; Windows itself is never copied.");
        return (true, $"{Name(from)} to {Name(to)}: supported. Only your own data moves; Windows itself is never copied. Apps are reinstalled for the new Windows, not copied.");
    }
}

// ---------- what a migration must NEVER copy: the operating system ----------
public static class OsGuard
{
    static readonly string SysRoot = SafeRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
    static string SafeRoot(string p) { try { return Path.GetPathRoot(p) ?? "C:\\"; } catch { return "C:\\"; } }

    // first folder under a drive root, on EVERY drive
    static readonly HashSet<string> OsTop = new(StringComparer.OrdinalIgnoreCase)
    { "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs", "MSOCache", "Config.Msi",
      "$WINDOWS.~BT", "$WINDOWS.~WS", "$WinREAgent", "$SysReset", "$GetCurrent", "Windows.old", "Boot", "EFI", "Documents and Settings", "ESD", "inetpub", "WindowsApps" };
    // driver packages and OEM setup folders: only on the system drive (a Drivers folder on D: may be the user's own download)
    static readonly HashSet<string> DriverTop = new(StringComparer.OrdinalIgnoreCase) { "Drivers", "Intel", "AMD", "NVIDIA", "SWSetup", "DELL", "OEM", "HP", "Lenovo" };
    static readonly HashSet<string> DefaultProfiles = new(StringComparer.OrdinalIgnoreCase) { "Default", "Default User", "All Users", "Public Desktop" };
    static readonly HashSet<string> ProfileJunctions = new(StringComparer.OrdinalIgnoreCase)
    { "AppData", "Application Data", "Local Settings", "Cookies", "NetHood", "PrintHood", "Recent", "SendTo", "Start Menu", "Templates", "MicrosoftEdgeBackups", "IntelGraphicsProfiles" };
    static readonly string[] RootFiles = { "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log", "DumpStack.log.tmp", "bootmgr", "BOOTNXT", "BOOTSECT.BAK", "bootTel.dat" };

    // null = allowed. Otherwise the reason, in words the user can read.
    // trusted = a folder Move It itself chose on purpose (bookmarks, editor settings): the AppData rule does not apply to it.
    public static string? WhyProtected(string path, bool trusted = false)
    {
        try
        {
            path = path.TrimEnd('\\', '/'); if (path.Length == 0) return null;
            var root = (Path.GetPathRoot(path + "\\") ?? "").TrimEnd('\\');
            bool sysDrive = string.Equals(root, SysRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return sysDrive ? "The whole system drive holds Windows. Choose folders on it instead." : null;
            var segs = path.Substring(root.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length == 0) return null;
            if (OsTop.Contains(segs[0])) return "Windows system folder (never copied)";
            if (sysDrive && DriverTop.Contains(segs[0])) return "Driver or manufacturer setup folder (never copied)";
            if (segs[0].Equals("Users", StringComparison.OrdinalIgnoreCase))
            {
                if (segs.Length == 1) return "The Users folder holds every account. Choose your own folders instead.";
                if (DefaultProfiles.Contains(segs[1])) return "Windows default profile (never copied)";
                if (segs.Length == 2) return "A whole user profile holds Windows settings and sign-ins. Choose its folders (Documents, Pictures ...) instead.";
                if (!trusted && ProfileJunctions.Contains(segs[2])) return "Program settings and caches (AppData) are handled by the apps step, not copied as files";
            }
            return null;
        }
        catch { return null; }
    }

    public static bool IsProtectedFile(string path)
    {
        var n = Path.GetFileName(path);
        if (n.Length == 0) return false;
        if (n.StartsWith("NTUSER.DAT", StringComparison.OrdinalIgnoreCase) || n.StartsWith("UsrClass.dat", StringComparison.OrdinalIgnoreCase) || n.Equals("ntuser.ini", StringComparison.OrdinalIgnoreCase)) return true;
        if (n.EndsWith(".regtrans-ms", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".blf", StringComparison.OrdinalIgnoreCase)) return true;
        var parent = Path.GetDirectoryName(path);
        if (parent != null && Path.GetPathRoot(path) is string r && string.Equals(parent.TrimEnd('\\'), r.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            foreach (var x in RootFiles) if (n.Equals(x, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

// ---------- junk: what is of no use on the new laptop, and why ----------
public enum JunkKind { Temp, Thumbs, Unfinished, CrashDump, LockFile, RecycleBin, Rebuildable, Cache, Log, Backup, ZeroByte, Installer, DuplicateCopy, UpdateLeftover }

public sealed record JunkItem(string Path, string Rel, long Bytes, JunkKind Kind, bool IsDir, long Length, DateTime Written);

public static class MigrationJunk
{
    static readonly string[] ThumbNames = { "Thumbs.db", "ehthumbs.db", "ehthumbs_vista.db", ".DS_Store" };
    static readonly string[] TempExts = { ".tmp", ".temp" };
    static readonly string[] UnfinishedExts = { ".crdownload", ".part", ".partial" };
    static readonly string[] RebuildDirs = { "node_modules", "__pycache__", ".pytest_cache", ".mypy_cache" };

    static readonly string[] CacheDirs = { "Cache", "Code Cache", "GPUCache", "CachedData", "INetCache", "CrashDumps", "WER", "Temp", "Thumbnail Cache", "ShaderCache", "DawnCache" };
    static readonly string[] UpdateLeftovers = { "$WINDOWS.~BT", "$WINDOWS.~WS", "$GetCurrent", "$SysReset", "Windows.old" };
    static readonly string[] InstallerWords = { "setup", "install", "installer" };
    static readonly System.Text.RegularExpressions.Regex CopyOf = new(@"^Copy of (?<n>.+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex Numbered = new(@"^(?<n>.+) \(\d{1,3}\)(?<e>\.[^.]+)?$", System.Text.RegularExpressions.RegexOptions.Compiled);
    const long DuplicateCompareMax = 64L << 20;   // identical-copy check reads both files: only for files up to 64 MB

    static bool InAppData(string path) => path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase);

    // length = size of the file when the caller has it (needed for the 0-byte rule); -1 = unknown
    public static JunkKind? OfFile(string path, long length = -1)
    {
        var n = Path.GetFileName(path); if (n.Length == 0) return null;
        if (n.StartsWith("~$", StringComparison.Ordinal)) return JunkKind.LockFile;
        foreach (var x in ThumbNames) if (n.Equals(x, StringComparison.OrdinalIgnoreCase)) return JunkKind.Thumbs;
        if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return JunkKind.Thumbs;   // Windows writes it again for each folder
        if (n.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".db", StringComparison.OrdinalIgnoreCase)) return JunkKind.Thumbs;
        var e = Path.GetExtension(n);
        foreach (var x in TempExts) if (e.Equals(x, StringComparison.OrdinalIgnoreCase)) return JunkKind.Temp;
        foreach (var x in UnfinishedExts) if (e.Equals(x, StringComparison.OrdinalIgnoreCase)) return JunkKind.Unfinished;
        if (e.Equals(".dmp", StringComparison.OrdinalIgnoreCase)) return JunkKind.CrashDump;
        if (e.Equals(".log", StringComparison.OrdinalIgnoreCase)) return JunkKind.Log;
        if (e.Equals(".bak", StringComparison.OrdinalIgnoreCase)) return JunkKind.Backup;
        // a broken empty file; empty marker files that programs need (.gitkeep, __init__.py ...) stay
        if (length == 0 && !n.StartsWith('.') && !n.Equals("__init__.py", StringComparison.OrdinalIgnoreCase) && !n.Equals("py.typed", StringComparison.OrdinalIgnoreCase)) return JunkKind.ZeroByte;
        if (IsOldInstaller(path, n, e)) return JunkKind.Installer;
        if (IsDuplicateCopy(path, n, e)) return JunkKind.DuplicateCopy;
        return null;
    }

    // an installer program in the top of a Downloads folder, named like an installer: the program it installed is moved by the apps list instead
    static bool IsOldInstaller(string path, string name, string ext)
    {
        if (!(ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || ext.Equals(".msi", StringComparison.OrdinalIgnoreCase) || ext.Equals(".msix", StringComparison.OrdinalIgnoreCase))) return false;
        var parent = Path.GetFileName(Path.GetDirectoryName(path)?.TrimEnd('\\', '/') ?? "");
        if (!parent.Equals("Downloads", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var w in InstallerWords) if (name.Contains(w, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // "Copy of x.docx" or "x (1).docx" is junk only when the original is in the same folder and has the same content
    static bool IsDuplicateCopy(string path, string name, string ext)
    {
        try
        {
            string? original = null; var dir = Path.GetDirectoryName(path); if (dir == null) return false;
            var m = CopyOf.Match(name);
            if (m.Success) original = Path.Combine(dir, m.Groups["n"].Value);
            else { var k = Numbered.Match(name); if (k.Success) original = Path.Combine(dir, k.Groups["n"].Value + k.Groups["e"].Value); }
            if (original == null || string.Equals(original, path, StringComparison.OrdinalIgnoreCase)) return false;
            var a = new FileInfo(path); var b = new FileInfo(original);
            if (!a.Exists || !b.Exists || a.Length != b.Length || a.Length > DuplicateCompareMax) return false;
            using var fa = a.OpenRead(); using var fb = b.OpenRead();
            var ba = new byte[81920]; var bb = new byte[81920];
            while (true)
            {
                int ra = fa.Read(ba, 0, ba.Length); int rb = 0;
                while (rb < ra) { int r = fb.Read(bb, rb, ra - rb); if (r <= 0) return false; rb += r; }
                if (ra == 0) return true;
                if (!ba.AsSpan(0, ra).SequenceEqual(bb.AsSpan(0, ra))) return false;
            }
        }
        catch { return false; }   // cannot compare: keep the file
    }

    static bool HasAny(string dir, params string[] patterns)
    {
        try { foreach (var p in patterns) if (Directory.EnumerateFileSystemEntries(dir, p).Any()) return true; } catch { }
        return false;
    }

    public static JunkKind? OfDir(string path)
    {
        var n = Path.GetFileName(path.TrimEnd('\\', '/')); if (n.Length == 0) return null;
        if (n.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) || n.Equals(".Trash", StringComparison.OrdinalIgnoreCase)) return JunkKind.RecycleBin;
        foreach (var x in RebuildDirs) if (n.Equals(x, StringComparison.OrdinalIgnoreCase)) return JunkKind.Rebuildable;
        foreach (var x in UpdateLeftovers) if (n.Equals(x, StringComparison.OrdinalIgnoreCase)) return JunkKind.UpdateLeftover;
        // caches: only inside AppData, so a folder you named "Cache" in Documents is never touched
        if (InAppData(path)) foreach (var x in CacheDirs) if (n.Equals(x, StringComparison.OrdinalIgnoreCase)) return JunkKind.Cache;
        // build output and virtual environments: only when the folder next to it proves the project type (a plain "build" or "dist" folder of documents stays)
        var parent = Path.GetDirectoryName(path.TrimEnd('\\', '/'));
        if (parent != null)
        {
            if ((n.Equals(".venv", StringComparison.OrdinalIgnoreCase) || n.Equals("venv", StringComparison.OrdinalIgnoreCase)) && File.Exists(Path.Combine(path, "pyvenv.cfg"))) return JunkKind.Rebuildable;
            if (n.Equals(".vs", StringComparison.OrdinalIgnoreCase) && HasAny(parent, "*.sln", "*.csproj", "*.vcxproj")) return JunkKind.Rebuildable;
            if (n.Equals(".gradle", StringComparison.OrdinalIgnoreCase) && HasAny(parent, "build.gradle*", "settings.gradle*")) return JunkKind.Rebuildable;
            if ((n.Equals("bin", StringComparison.OrdinalIgnoreCase) || n.Equals("obj", StringComparison.OrdinalIgnoreCase)) && HasAny(parent, "*.csproj", "*.vbproj", "*.fsproj", "*.vcxproj")) return JunkKind.Rebuildable;
            if (n.Equals("target", StringComparison.OrdinalIgnoreCase) && HasAny(parent, "Cargo.toml", "pom.xml")) return JunkKind.Rebuildable;
            if ((n.Equals("dist", StringComparison.OrdinalIgnoreCase) || n.Equals("build", StringComparison.OrdinalIgnoreCase)) && HasAny(parent, "package.json", "pyproject.toml", "setup.py", "CMakeLists.txt", "build.gradle*")) return JunkKind.Rebuildable;
        }
        return null;
    }

    public static string Title(JunkKind k) => k switch
    {
        JunkKind.Temp => "Temporary files", JunkKind.Thumbs => "Picture-preview caches", JunkKind.Unfinished => "Unfinished downloads", JunkKind.CrashDump => "Crash dumps",
        JunkKind.LockFile => "Office lock files", JunkKind.RecycleBin => "Recycle Bin folders", JunkKind.Cache => "App and browser caches", JunkKind.Log => "Log files",
        JunkKind.Backup => "Backup copies (.bak)", JunkKind.ZeroByte => "Empty (0 byte) files", JunkKind.Installer => "Old installer programs", JunkKind.DuplicateCopy => "Identical copies",
        JunkKind.UpdateLeftover => "Windows Update leftovers", _ => "Rebuildable folders"
    };

    public static string Why(JunkKind k) => k switch
    {
        JunkKind.Temp => "Apps create .tmp files while they work and forget them. They are of no use on a new laptop.",
        JunkKind.Thumbs => "Windows rebuilds picture previews by itself (Thumbs.db and similar).",
        JunkKind.Unfinished => "Half-downloaded files (.crdownload, .part). They cannot be opened.",
        JunkKind.CrashDump => "Memory dumps from crashed apps. Only developers need them.",
        JunkKind.LockFile => "Hidden ~$ files that Office leaves while a document is open.",
        JunkKind.RecycleBin => "Things you already deleted. Empty the Recycle Bin in Windows if you want the space back.",
        JunkKind.Cache => "Browser and app caches are filled again by the app. Bookmarks and settings are carried separately.",
        JunkKind.Log => "Log files only record what a program did. They are of no use on a new laptop.",
        JunkKind.Backup => "Automatic .bak copies of other files. The original file is the one that moves.",
        JunkKind.ZeroByte => "Files with no content (usually broken or left over).",
        JunkKind.Installer => "Setup programs in Downloads. The app itself is installed again from the apps list.",
        JunkKind.DuplicateCopy => "\"Copy of ...\" or \"name (1)\" files that are identical to the original next to them. The original moves.",
        JunkKind.UpdateLeftover => "Folders Windows keeps after an update ($WINDOWS.~BT, Windows.old). Windows removes them itself.",
        _ => "node_modules, __pycache__ and similar folders are created again by the program that needs them."
    };

    // Is deleting it from the OLD laptop a reasonable suggestion? The Recycle Bin is Windows' own job. Rebuildable folders are only offered, never pre-ticked.
    public static bool CanSuggestDelete(JunkKind k) => k != JunkKind.RecycleBin;
    public static bool DeletePreTicked(JunkKind k) => k is JunkKind.Temp or JunkKind.Thumbs or JunkKind.Unfinished or JunkKind.CrashDump or JunkKind.LockFile;

    // Size of a junk folder. Stops counting after 100,000 files; the number then says "at least".
    public static long DirBytes(string dir, out bool partial)
    {
        long total = 0; int n = 0; partial = false;
        try
        {
            var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opt))
            {
                try { total += f.Length; } catch { }
                if (++n >= 100000) { partial = true; break; }
            }
        }
        catch { }
        return total;
    }
}

// ---------- AUTOMATIC mode: Move It decides ----------
public sealed class AutoSelection
{
    public List<ScanRoot> Roots { get; } = new();
    public bool AppList = true, DesktopLook = true;
    public List<string> Notes { get; } = new();    // for the summary: what Automatic looked at and left out on purpose
}

public static class AutoPlan
{
    // Rules, in plain words:
    //  - your own folders: Desktop, Documents, Downloads, Pictures, Videos, Music
    //  - browser bookmarks, game saves, editor settings, the list of installed apps, desktop shortcuts and wallpaper
    //  - every OTHER fixed drive (D:, E: ...): its folders and files, except what OsGuard / the junk rules / the secret rules leave out
    //  - never: the Windows drive's system folders, Program Files, ProgramData, drivers, AppData, registry hives, page / hibernation files
    public static AutoSelection Build()
    {
        var a = new AutoSelection();
        a.Roots.AddRange(MigrationCatalog.Personal(true, true, true, true, true, true));
        a.Roots.AddRange(MigrationCatalog.Browser());
        a.Roots.AddRange(MigrationCatalog.Games());
        a.Roots.AddRange(MigrationCatalog.DevSettings());
        string sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed) continue;
                if (string.Equals(d.Name, sys, StringComparison.OrdinalIgnoreCase)) continue;
                if (!d.IsReady) { a.Notes.Add($"Drive {d.Name.TrimEnd('\\')} was not read (locked or not ready)."); continue; }
                a.Roots.AddRange(DriveRoots(d.Name));
            }
            catch { a.Notes.Add($"Drive {d.Name.TrimEnd('\\')} could not be read."); }
        }
        return a;
    }

    // The top level of one drive, one root per folder / file, so a protected folder never takes the whole drive down with it.
    public static List<ScanRoot> DriveRoots(string driveRoot)
    {
        var l = new List<ScanRoot>(); string letter = driveRoot.Substring(0, 1).ToUpperInvariant();
        string cat = $"Drive {letter}:";
        try
        {
            foreach (var e in new DirectoryInfo(driveRoot).EnumerateFileSystemInfos())
            {
                try
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (e is DirectoryInfo)
                    {
                        if (OsGuard.WhyProtected(e.FullName) != null) continue;
                        if ((e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System)) continue;
                    }
                    else if (OsGuard.IsProtectedFile(e.FullName) || Sensitive.IsBlockedFile(e.FullName)) continue;
                    l.Add(new ScanRoot { Category = cat, Name = e.Name, Path = e.FullName, DestPrefix = e is DirectoryInfo ? $"Drives/{letter}/{e.Name}" : $"Drives/{letter}" });   // PHASE 13: a single file already gets its own name from the scanner
                }
                catch { }
            }
        }
        catch { }
        return l;
    }
}

// ---------- time and space ----------
public static class MigrationEstimate
{
    // Used only when the speed could not be measured. Deliberately cautious.
    public static double AssumedBps(bool cable) => cable ? 60e6 : 12e6;

    // copy + a little per file + the check of every file on both laptops (SHA-256, both sides at the same time)
    public static TimeSpan Time(long bytes, int files, double bps)
    {
        double copy = bytes / Math.Max(bps, 1e6);
        double perFile = files * 0.004;
        double verify = bytes / 150e6;
        return TimeSpan.FromSeconds(copy + perFile + verify);
    }

    // space the NEW laptop needs: the data plus a safety margin (5 %, at least 512 MB) for temporary copies and the file system
    public static long SpaceNeeded(long bytes) => bytes + Math.Max(bytes / 20, 512L << 20);

    public static string Human(TimeSpan t)
    {
        if (t.TotalSeconds < 90) return "about a minute";
        if (t.TotalMinutes < 30) return $"about {Math.Ceiling(t.TotalMinutes):0} minutes";
        if (t.TotalMinutes < 90) return $"about {Math.Round(t.TotalMinutes / 5) * 5:0} minutes";
        return $"about {t.TotalHours:0.#} hours";
    }
}
