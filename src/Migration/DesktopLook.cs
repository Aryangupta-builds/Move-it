using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MoveIt;

// "Desktop shortcuts and wallpaper" for a laptop-to-laptop migration.
//
// OLD laptop (read-only, nothing is changed or deleted here):
//   Stage() reads the shortcuts (.lnk) of this user's Desktop and of the shared "Public" Desktop, copies the Internet shortcuts (.url),
//   and copies the picture that is the wallpaper right now. Everything goes into ONE small temporary folder (desktop-look.json,
//   wallpaper.*, Urls\*.url) that is sent like any other category under the name "DesktopLook". The normal file transfer is used:
//   there is no new network behaviour, so an older Move It on the other side simply stores the folder and ignores it.
//
// NEW laptop (only when the person presses the button in the dialog or in Utilities):
//   Apply() creates the shortcuts on THIS user's Desktop (never an existing one is replaced, never the Public Desktop, no administrator rights),
//   changes paths that pointed into the old user profile to the new profile, and skips a shortcut whose target does not exist here yet
//   (the app is not installed) - run it again later and the missing ones are added. The wallpaper is copied to %LocalAppData%\MoveIt\DesktopLook
//   and set for the current user.
//
// Also moved: the position of every desktop icon (read from and set on the desktop list view by name, scaled to the new screen size; it does nothing
// while "Auto arrange icons" is on), Store-app shortcuts (by their AppsFolder name, only when this laptop knows the app), shortcuts in desktop sub-folders,
// and one wallpaper picture per monitor. "Undo desktop look" puts the earlier wallpapers back and sends what was added to the Recycle Bin.
// Not possible: slideshow and Windows Spotlight are not copied (Windows keeps them in its own cloud/theme store); the picture shown at that moment is sent as a normal wallpaper.
// Written, NOT compiled, NOT tested.
public static class DesktopLook
{
    public const string Folder = "DesktopLook";                 // DestPrefix on the new laptop, under the save folder
    public const string ManifestName = "desktop-look.json";
    const long MaxWallpaperBytes = 80L * 1024 * 1024;
    const string StageParent = "MoveIt-DesktopLook";

    public sealed class ShortcutInfo
    {
        public string Name { get; set; } = "";        // file name without ".lnk"
        public string Target { get; set; } = "";
        public string Args { get; set; } = "";
        public string WorkDir { get; set; } = "";
        public string Icon { get; set; } = "";
        public int IconIndex { get; set; }
        public string Description { get; set; } = "";
        public int ShowCmd { get; set; } = 1;
        public bool FromPublic { get; set; }          // came from the shared Desktop of the old laptop
        public string SubDir { get; set; } = "";      // folder on the Desktop it was in ("" = on the Desktop itself), at most 3 levels
        public string ParsingName { get; set; } = ""; // Store apps: "shell:AppsFolder\<id>" instead of a file path
    }

    public sealed class IconPos { public string Name { get; set; } = ""; public int X { get; set; } public int Y { get; set; } }
    public sealed class MonitorWallpaper { public int Index { get; set; } public string File { get; set; } = ""; public int Width { get; set; } public int Height { get; set; } }

    public sealed class Manifest
    {
        public int Version { get; set; } = 1;
        public string FromProfile { get; set; } = "";
        public string FromDevice { get; set; } = "";
        public string WallpaperFile { get; set; } = "";   // file name inside the DesktopLook folder, "" = none
        public int WallpaperStyle { get; set; } = 10;
        public int TileWallpaper { get; set; }
        public int Position { get; set; } = -1;                       // IDesktopWallpaper position: 0 center 1 tile 2 stretch 3 fit 4 fill 5 span, -1 unknown
        public List<MonitorWallpaper> Monitors { get; set; } = new(); // one picture per monitor (empty on an old package: WallpaperFile is used)
        public int ScreenWidth { get; set; }
        public int ScreenHeight { get; set; }
        public List<IconPos> Icons { get; set; } = new();
        public List<ShortcutInfo> Shortcuts { get; set; } = new();
        public List<string> UrlFiles { get; set; } = new();   // names inside DesktopLook\Urls
    }

    public sealed class Plan
    {
        public List<string> Create = new(), Exists = new(), MissingTarget = new(), Blocked = new();
        public int Urls, UrlsExisting;
        public bool Wallpaper;
        public int Icons;
    }

    // ---------------------------------------------------------------- shell link (COM)
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLinkCoClass { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010B-0000-0000-C000-000000000046")]
    interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    [ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")] class DesktopWallpaperCoClass { }

    // only the first methods of IDesktopWallpaper (in header order) are declared: that is all that is called
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out RECT displayRect);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdnName, out IntPtr ppszName);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);
    [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);
    const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SpiGetString(uint action, uint param, StringBuilder buffer, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SpiSetString(uint action, uint param, string value, uint winIni);

    const uint SPI_GETDESKWALLPAPER = 0x0073, SPI_SETDESKWALLPAPER = 0x0014, SPIF_UPDATEINIFILE = 0x01, SPIF_SENDCHANGE = 0x02;

    // ---------------------------------------------------------------- helpers
    static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string UserDesktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    static string PublicDesktop => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
    static string LocalFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "DesktopLook");

    static string Str(StringBuilder sb) => sb.ToString().TrimEnd('\0');

    // a path that begins with the old user profile is moved to this user's profile (C:\Users\Old\... -> C:\Users\New\...)
    static string Remap(string s, string oldProfile)
    {
        if (string.IsNullOrEmpty(s) || string.IsNullOrEmpty(oldProfile)) return s;
        var op = oldProfile.TrimEnd('\\');
        if (s.StartsWith(op, StringComparison.OrdinalIgnoreCase) && (s.Length == op.Length || s[op.Length] == '\\')) return Profile.TrimEnd('\\') + s.Substring(op.Length);
        return s;
    }

    // script hosts and similar: a shortcut that starts one of them WITH arguments is never created from another laptop's package
    static readonly HashSet<string> RiskyHosts = new(StringComparer.OrdinalIgnoreCase)
    { "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "msiexec.exe", "bitsadmin.exe", "certutil.exe", "forfiles.exe" };

    static bool IsRisky(ShortcutInfo s) => !string.IsNullOrWhiteSpace(s.Args) && RiskyHosts.Contains(Path.GetFileName(s.Target));

    static string SafeName(string n)
    {
        n = Path.GetFileName((n ?? "").Replace('/', '\\'));
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.Trim().TrimEnd('.');
        return n.Length > 120 ? n.Substring(0, 120) : n;
    }

    static ShortcutInfo? ReadLink(string file, bool fromPublic)
    {
        object? o = null;
        try
        {
            o = new ShellLinkCoClass();
            var pf = (IPersistFile)o; pf.Load(file, 0);   // STGM_READ
            var l = (IShellLinkW)o;
            var path = new StringBuilder(1024); l.GetPath(path, path.Capacity, IntPtr.Zero, 0);
            var target = Str(path); string parsing = "";
            if (target.Length == 0)
            {
                // a Store app: no file path. Its name in the Apps folder is moved instead (only "shell:AppsFolder\..." names are accepted)
                l.GetIDList(out IntPtr pidl);
                if (pidl == IntPtr.Zero) return null;
                try
                {
                    if (SHGetNameFromIDList(pidl, SIGDN_DESKTOPABSOLUTEPARSING, out IntPtr pn) == 0 && pn != IntPtr.Zero)
                    {
                        try { parsing = Marshal.PtrToStringUni(pn) ?? ""; } finally { Marshal.FreeCoTaskMem(pn); }
                    }
                }
                finally { ILFree(pidl); }
                if (!parsing.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)) return null;
            }
            var args = new StringBuilder(2048); l.GetArguments(args, args.Capacity);
            var wd = new StringBuilder(1024); l.GetWorkingDirectory(wd, wd.Capacity);
            var desc = new StringBuilder(1024); l.GetDescription(desc, desc.Capacity);
            var ic = new StringBuilder(1024); l.GetIconLocation(ic, ic.Capacity, out int icIndex);
            l.GetShowCmd(out int show);
            return new ShortcutInfo
            {
                Name = Path.GetFileNameWithoutExtension(file), Target = target, ParsingName = parsing, Args = Str(args), WorkDir = Str(wd), Description = Str(desc),
                Icon = Str(ic), IconIndex = icIndex, ShowCmd = show is 1 or 3 or 7 ? show : 1, FromPublic = fromPublic
            };
        }
        catch { return null; }
        finally { if (o != null) { try { Marshal.FinalReleaseComObject(o); } catch { } } }
    }

    static IEnumerable<string> Files(string dir, string pattern)
    {
        try { if (!Directory.Exists(dir)) return Array.Empty<string>(); return Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    // .lnk files of the Desktop and of its sub-folders (3 levels), with the folder they were in
    static List<(string file, string sub)> LinkFiles(string root)
    {
        var l = new List<(string, string)>();
        void Walk(string dir, string sub, int depth)
        {
            foreach (var f in Files(dir, "*.lnk")) l.Add((f, sub));
            if (depth >= 3) return;
            try
            {
                foreach (var d in Directory.EnumerateDirectories(dir).ToList())
                {
                    var n = Path.GetFileName(d);
                    try { if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                    Walk(d, sub.Length == 0 ? n : sub + "\\" + n, depth + 1);
                }
            }
            catch { }
        }
        try { if (Directory.Exists(root)) Walk(root, "", 0); } catch { }
        return l;
    }

    static string? CurrentWallpaperPath()
    {
        try
        {
            var sb = new StringBuilder(520);
            if (!SpiGetString(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0)) return null;
            var p = Str(sb);
            return p.Length > 0 && File.Exists(p) ? p : null;
        }
        catch { return null; }
    }

    static string WallpaperExt(byte[] head)
    {
        if (head.Length > 3 && head[0] == 0xFF && head[1] == 0xD8) return ".jpg";
        if (head.Length > 7 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47) return ".png";
        if (head.Length > 1 && head[0] == (byte)'B' && head[1] == (byte)'M') return ".bmp";
        return "";   // anything else is not sent (never a program or script under a picture name)
    }

    static (int style, int tile) ReadStyle()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            int style = int.TryParse(k?.GetValue("WallpaperStyle") as string, out var s) ? s : 10;
            int tile = int.TryParse(k?.GetValue("TileWallpaper") as string, out var t) ? t : 0;
            return (style, tile);
        }
        catch { return (10, 0); }
    }

    // ---------------------------------------------------------------- desktop icon positions (the desktop list view, same way for read and write)
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr VirtualAllocEx(IntPtr proc, IntPtr addr, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")] static extern bool VirtualFreeEx(IntPtr proc, IntPtr addr, UIntPtr size, uint type);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr proc, IntPtr addr, byte[] buf, UIntPtr size, out UIntPtr read);
    [DllImport("kernel32.dll")] static extern bool WriteProcessMemory(IntPtr proc, IntPtr addr, byte[] buf, UIntPtr size, out UIntPtr written);

    const uint LVM_GETITEMCOUNT = 0x1004, LVM_SETITEMPOSITION = 0x100F, LVM_GETITEMPOSITION = 0x1010, LVM_GETITEMTEXTW = 0x1073;

    static IntPtr FindDesktopList()
    {
        try
        {
            var def = FindWindowEx(FindWindow("Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
            if (def == IntPtr.Zero)
            {
                IntPtr w = IntPtr.Zero;
                while ((w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
                { def = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null); if (def != IntPtr.Zero) break; }
            }
            return def == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(def, IntPtr.Zero, "SysListView32", null);
        }
        catch { return IntPtr.Zero; }
    }

    // name + position of every icon on the desktop. Needs a 64-bit Move It (the list view item layout below is the 64-bit one); otherwise returns nothing.
    static List<IconPos> ReadIcons()
    {
        var res = new List<IconPos>();
        if (!Environment.Is64BitProcess) return res;
        IntPtr list = FindDesktopList(); if (list == IntPtr.Zero) return res;
        GetWindowThreadProcessId(list, out uint pid);
        IntPtr proc = OpenProcess(0x0008 | 0x0010 | 0x0020 | 0x0400, false, pid);   // VM_OPERATION | VM_READ | VM_WRITE | QUERY_INFORMATION
        if (proc == IntPtr.Zero) return res;
        IntPtr mem = IntPtr.Zero;
        try
        {
            mem = VirtualAllocEx(proc, IntPtr.Zero, (UIntPtr)4096, 0x3000, 0x04);
            if (mem == IntPtr.Zero) return res;
            int count = (int)SendMessage(list, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
            for (int i = 0; i < Math.Min(count, 600); i++)
            {
                var lv = new byte[88];                                   // LVITEMW, 64-bit layout
                BitConverter.GetBytes(1).CopyTo(lv, 0);                  // mask = LVIF_TEXT
                BitConverter.GetBytes(i).CopyTo(lv, 4);                  // iItem
                BitConverter.GetBytes((long)mem + 512).CopyTo(lv, 24);   // pszText
                BitConverter.GetBytes(260).CopyTo(lv, 32);               // cchTextMax
                if (!WriteProcessMemory(proc, mem, lv, (UIntPtr)lv.Length, out _)) continue;
                SendMessage(list, LVM_GETITEMTEXTW, (IntPtr)i, mem);
                var tb = new byte[520];
                if (!ReadProcessMemory(proc, mem + 512, tb, (UIntPtr)tb.Length, out _)) continue;
                var name = Encoding.Unicode.GetString(tb); int z = name.IndexOf('\0'); if (z >= 0) name = name.Substring(0, z);
                if (name.Length == 0) continue;
                SendMessage(list, LVM_GETITEMPOSITION, (IntPtr)i, mem + 1024);
                var pb = new byte[8];
                if (!ReadProcessMemory(proc, mem + 1024, pb, (UIntPtr)8, out _)) continue;
                res.Add(new IconPos { Name = name, X = BitConverter.ToInt32(pb, 0), Y = BitConverter.ToInt32(pb, 4) });
            }
        }
        catch { }
        finally { if (mem != IntPtr.Zero) VirtualFreeEx(proc, mem, UIntPtr.Zero, 0x8000); CloseHandle(proc); }
        return res;
    }

    // moves the icons whose name matches. Waits (up to ~8 s) for Explorer to show the new shortcuts first. Does nothing when "Auto arrange icons" is on.
    static int PlaceIcons(Manifest m)
    {
        if (m.Icons.Count == 0 || !Environment.Is64BitProcess) return 0;
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
        double fx = m.ScreenWidth > 0 && w > 0 ? (double)w / m.ScreenWidth : 1, fy = m.ScreenHeight > 0 && h > 0 ? (double)h / m.ScreenHeight : 1;
        var want = new Dictionary<string, IconPos>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in m.Icons) want[i.Name] = i;
        IntPtr list = IntPtr.Zero; int moved = 0;
        for (int tries = 0; tries < 16; tries++)
        {
            list = FindDesktopList();
            if (list != IntPtr.Zero && CurrentNames(list).Count(n => want.ContainsKey(n)) >= Math.Min(want.Count, m.Shortcuts.Count + 2)) break;
            Thread.Sleep(500);
        }
        if (list == IntPtr.Zero) return 0;
        var names = CurrentNames(list);
        for (int i = 0; i < names.Count; i++)
        {
            if (!want.TryGetValue(names[i], out var p)) continue;
            int x = Math.Max(0, (int)Math.Round(p.X * fx)), y = Math.Max(0, (int)Math.Round(p.Y * fy));
            SendMessage(list, LVM_SETITEMPOSITION, (IntPtr)i, (IntPtr)((y << 16) | (x & 0xFFFF)));
            moved++;
        }
        return moved;
    }

    static List<string> CurrentNames(IntPtr list)
    {
        var res = new List<string>();
        GetWindowThreadProcessId(list, out uint pid);
        IntPtr proc = OpenProcess(0x0008 | 0x0010 | 0x0020 | 0x0400, false, pid); if (proc == IntPtr.Zero) return res;
        IntPtr mem = IntPtr.Zero;
        try
        {
            mem = VirtualAllocEx(proc, IntPtr.Zero, (UIntPtr)4096, 0x3000, 0x04); if (mem == IntPtr.Zero) return res;
            int count = (int)SendMessage(list, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
            for (int i = 0; i < Math.Min(count, 600); i++)
            {
                var lv = new byte[88];
                BitConverter.GetBytes(1).CopyTo(lv, 0); BitConverter.GetBytes(i).CopyTo(lv, 4); BitConverter.GetBytes((long)mem + 512).CopyTo(lv, 24); BitConverter.GetBytes(260).CopyTo(lv, 32);
                string name = "";
                if (WriteProcessMemory(proc, mem, lv, (UIntPtr)lv.Length, out _))
                {
                    SendMessage(list, LVM_GETITEMTEXTW, (IntPtr)i, mem);
                    var tb = new byte[520];
                    if (ReadProcessMemory(proc, mem + 512, tb, (UIntPtr)tb.Length, out _)) { name = Encoding.Unicode.GetString(tb); int z = name.IndexOf('\0'); if (z >= 0) name = name.Substring(0, z); }
                }
                res.Add(name);
            }
        }
        catch { }
        finally { if (mem != IntPtr.Zero) VirtualFreeEx(proc, mem, UIntPtr.Zero, 0x8000); CloseHandle(proc); }
        return res;
    }

    // ---------------------------------------------------------------- wallpaper per monitor
    static int PositionFromStyle(int style, int tile) => tile == 1 ? 1 : style switch { 0 => 0, 2 => 2, 6 => 3, 10 => 4, 22 => 5, _ => 4 };

    // one entry per monitor: (index, picture path or "", width, height)
    static List<(int index, string path, int w, int h)> ReadMonitors(out int position)
    {
        position = -1; var res = new List<(int, string, int, int)>();
        object? o = null;
        try
        {
            o = new DesktopWallpaperCoClass(); var dw = (IDesktopWallpaper)o;
            uint n = dw.GetMonitorDevicePathCount();
            for (uint i = 0; i < n && i < 8; i++)
            {
                var id = dw.GetMonitorDevicePathAt(i);
                string wp = ""; try { wp = dw.GetWallpaper(id) ?? ""; } catch { }
                int w = 0, h = 0; try { dw.GetMonitorRECT(id, out RECT r); w = r.Right - r.Left; h = r.Bottom - r.Top; } catch { }
                res.Add(((int)i, wp, w, h));
            }
            try { position = dw.GetPosition(); } catch { }
        }
        catch { }
        finally { if (o != null) { try { Marshal.FinalReleaseComObject(o); } catch { } } }
        return res;
    }

    // ---------------------------------------------------------------- old laptop
    // What the checkbox row shows before anything is sent: counts and the wallpaper size. Read-only.
    public static (int shortcuts, int urls, long wallpaperBytes) Preview()
    {
        int sc = 0, urls = 0; long wp = 0;
        foreach (var dir in new[] { UserDesktop, PublicDesktop })
        {
            foreach (var (f, _) in LinkFiles(dir)) if (ReadLink(f, false) != null) sc++;
            urls += Files(dir, "*.url").Count();
        }
        var w = CurrentWallpaperPath();
        if (w != null) { try { wp = new FileInfo(w).Length; } catch { } }
        return (sc, urls, wp);
    }

    // copies one wallpaper picture into the package (only a real jpg/png/bmp); returns the file name inside the package or ""
    static string CopyPicture(string from, string dir, string baseName)
    {
        try
        {
            if (from.Length == 0 || !File.Exists(from)) return "";
            if (new FileInfo(from).Length > MaxWallpaperBytes) return "";
            byte[] head = new byte[16]; int n;
            using (var fs = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) n = fs.Read(head, 0, head.Length);
            var ext = WallpaperExt(head.AsSpan(0, n).ToArray()); if (ext.Length == 0) return "";
            using (var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(Path.Combine(dir, baseName + ext), FileMode.Create, FileAccess.Write)) src.CopyTo(dst);
            return baseName + ext;
        }
        catch { return ""; }
    }

    // Writes the package into a fresh temporary folder and returns it as a ScanRoot for the normal migration pipeline.
    // Returns null when there is nothing to send. The temporary folder is under %TEMP%: the "free up the old laptop" step never deletes it.
    public static ScanRoot? Stage(string deviceName, out string note)
    {
        note = "";
        try
        {
            var parent = Path.Combine(Path.GetTempPath(), StageParent);
            try { if (Directory.Exists(parent)) Directory.Delete(parent, true); } catch { }   // an older package of a previous run
            var dir = Path.Combine(parent, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(dir, "Urls"));

            var m = new Manifest { FromProfile = Profile, FromDevice = deviceName, ScreenWidth = GetSystemMetrics(0), ScreenHeight = GetSystemMetrics(1) };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int noPath = 0;
            foreach (var (d, pub) in new[] { (UserDesktop, false), (PublicDesktop, true) })
            {
                foreach (var (f, sub) in LinkFiles(d))
                {
                    var s = ReadLink(f, pub);
                    if (s == null) { noPath++; continue; }
                    s.SubDir = sub;
                    if (seen.Add(sub + "\\" + SafeName(s.Name))) m.Shortcuts.Add(s);   // the user's own Desktop wins over the shared one
                }
                foreach (var f in Files(d, "*.url"))
                {
                    var n = SafeName(Path.GetFileName(f));
                    try { var fi = new FileInfo(f); if (fi.Length > 64 * 1024 || !seen.Add("\\" + n)) continue; File.Copy(f, Path.Combine(dir, "Urls", n), true); m.UrlFiles.Add(n); } catch { }
                }
            }

            // wallpaper: one picture per monitor (the same picture is stored once), the old single way as a fallback
            var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (idx, path, w, h) in ReadMonitors(out int pos))
            {
                if (path.Length == 0) continue;
                if (!copied.TryGetValue(path, out var fn)) { fn = CopyPicture(path, dir, "wallpaper" + (copied.Count == 0 ? "" : "_" + (copied.Count + 1))); copied[path] = fn; }
                if (fn.Length > 0) m.Monitors.Add(new MonitorWallpaper { Index = idx, File = fn, Width = w, Height = h });
                m.Position = pos;
            }
            (m.WallpaperStyle, m.TileWallpaper) = ReadStyle();
            if (m.Position < 0) m.Position = PositionFromStyle(m.WallpaperStyle, m.TileWallpaper);
            if (m.Monitors.Count > 0) m.WallpaperFile = m.Monitors[0].File;
            else m.WallpaperFile = CopyPicture(CurrentWallpaperPath() ?? "", dir, "wallpaper");

            m.Icons = ReadIcons();
            bool personal = DesktopPersonalization.WriteTo(dir);   // theme, accent, taskbar, Explorer, mouse: a fixed allow-list of current-user settings

            if (m.Shortcuts.Count == 0 && m.UrlFiles.Count == 0 && m.WallpaperFile.Length == 0 && !personal) { note = "No desktop shortcuts and no wallpaper picture were found."; try { Directory.Delete(parent, true); } catch { } return null; }
            if (noPath > 0) note = $"{noPath} shortcut(s) could not be read (no file path and no Apps folder name) and were left out.";
            File.WriteAllText(Path.Combine(dir, ManifestName), JsonSerializer.Serialize(m, AppJsonIndented.Default.LookManifest), new UTF8Encoding(false));
            return new ScanRoot { Category = "Desktop look", Name = "Desktop shortcuts and wallpaper", Path = dir, DestPrefix = Folder };
        }
        catch (Exception ex) { note = "Could not prepare the desktop shortcuts and wallpaper: " + ex.Message; return null; }
    }

    // ---------------------------------------------------------------- new laptop
    public static string? FindManifest(string saveFolder)
    {
        try { var p = Path.Combine(saveFolder, Folder, ManifestName); return File.Exists(p) ? p : null; } catch { return null; }
    }

    public static Manifest? Read(string manifestPath)
    {
        try
        {
            var fi = new FileInfo(manifestPath);
            if (!fi.Exists || fi.Length > 4 * 1024 * 1024) return null;
            var m = JsonSerializer.Deserialize(File.ReadAllText(manifestPath), AppJson.Default.LookManifest);
            return m != null && m.Version == 1 ? m : null;
        }
        catch { return null; }
    }

    static bool TargetHere(string p) { try { return p.Length > 0 && (File.Exists(p) || Directory.Exists(p)); } catch { return false; } }

    // does this laptop know that Store app? (parsing succeeds only for an installed app)
    static bool AppKnown(string parsing)
    {
        try { if (SHParseDisplayName(parsing, IntPtr.Zero, out IntPtr pidl, 0, out _) != 0 || pidl == IntPtr.Zero) return false; ILFree(pidl); return true; }
        catch { return false; }
    }

    // the Desktop folder a shortcut goes into: the Desktop itself or a sub-folder with safe names (no "..", at most 3 levels)
    static string DeskFolder(string sub)
    {
        var d = UserDesktop;
        if (string.IsNullOrEmpty(sub)) return d;
        foreach (var seg in sub.Split('\\', StringSplitOptions.RemoveEmptyEntries).Take(3)) { var n = SafeName(seg); if (n.Length == 0 || n == "." || n == "..") return d; d = Path.Combine(d, n); }
        return d;
    }

    // Dry run: what Apply would do. Changes nothing.
    public static Plan Preview(Manifest m, string packageDir)
    {
        var plan = new Plan();
        foreach (var s in m.Shortcuts)
        {
            var name = SafeName(s.Name); if (name.Length == 0) continue;
            if (File.Exists(Path.Combine(DeskFolder(s.SubDir), name + ".lnk"))) { plan.Exists.Add(name); continue; }
            if (IsRisky(s)) { plan.Blocked.Add(name); continue; }
            bool here = s.ParsingName.Length > 0 ? s.ParsingName.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase) && AppKnown(s.ParsingName) : TargetHere(Remap(s.Target, m.FromProfile));
            if (!here) { plan.MissingTarget.Add(name); continue; }
            plan.Create.Add(name);
        }
        foreach (var u in m.UrlFiles)
        {
            var n = SafeName(u); if (n.Length == 0) continue;
            if (File.Exists(Path.Combine(UserDesktop, n))) plan.UrlsExisting++;
            else if (File.Exists(Path.Combine(packageDir, "Urls", n))) plan.Urls++;
        }
        plan.Wallpaper = PictureFiles(m).Any(f => WallpaperExt(ReadHead(Path.Combine(packageDir, SafeName(f)))).Length > 0);
        plan.Icons = m.Icons.Count;
        return plan;
    }

    static IEnumerable<string> PictureFiles(Manifest m)
        => m.Monitors.Select(x => x.File).Concat(new[] { m.WallpaperFile }).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase);

    static byte[] ReadHead(string p)
    {
        try { using var fs = File.OpenRead(p); var b = new byte[16]; int n = fs.Read(b, 0, b.Length); return b.AsSpan(0, n).ToArray(); } catch { return Array.Empty<byte>(); }
    }

    // ---------------------------------------------------------------- undo log
    public sealed class PrevWallpaper { public int Index { get; set; } public string File { get; set; } = ""; }
    public sealed class AppliedLog
    {
        public List<string> Files { get; set; } = new();          // shortcuts, links and copied Desktop items that Move It added
        public List<PrevWallpaper> Previous { get; set; } = new(); // the wallpapers before the first Apply (copies in the local folder)
        public int PreviousPosition { get; set; } = -1;
        public bool HasPrevious { get; set; }
    }

    static string LogPath => Path.Combine(LocalFolder, "applied.json");
    static AppliedLog LoadLog() { try { return File.Exists(LogPath) ? JsonSerializer.Deserialize(File.ReadAllText(LogPath), AppJson.Default.LookAppliedLog) ?? new() : new(); } catch { return new(); } }
    static void SaveLog(AppliedLog l) { try { Directory.CreateDirectory(LocalFolder); File.WriteAllText(LogPath, JsonSerializer.Serialize(l, AppJson.Default.LookAppliedLog), new UTF8Encoding(false)); } catch { } }
    public static bool CanUndo() { var l = LoadLog(); return l.Files.Count > 0 || l.HasPrevious || DesktopPersonalization.CanUndo(); }

    public sealed record Result(int Created, int Urls, bool WallpaperSet, string WallpaperNote, List<string> Failed, int IconsMoved);

    // Creates what Preview(m) listed. Never replaces an existing shortcut or file. Everything added is written to the undo log.
    public static Result Apply(Manifest m, string packageDir, bool wallpaper, bool icons = true)
    {
        var failed = new List<string>(); int created = 0, urls = 0; var log = LoadLog(); var desk = UserDesktop;
        try { Directory.CreateDirectory(desk); } catch { }

        foreach (var s in m.Shortcuts)
        {
            var name = SafeName(s.Name); if (name.Length == 0) continue;
            var folder = DeskFolder(s.SubDir); var file = Path.Combine(folder, name + ".lnk");
            if (File.Exists(file) || IsRisky(s)) continue;
            bool store = s.ParsingName.Length > 0;
            var target = store ? "" : Remap(s.Target, m.FromProfile);
            if (store ? !(s.ParsingName.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase) && AppKnown(s.ParsingName)) : !TargetHere(target)) continue;
            object? o = null; IntPtr pidl = IntPtr.Zero;
            try
            {
                Directory.CreateDirectory(folder);
                o = new ShellLinkCoClass();
                var l = (IShellLinkW)o;
                if (store)
                {
                    if (SHParseDisplayName(s.ParsingName, IntPtr.Zero, out pidl, 0, out _) != 0 || pidl == IntPtr.Zero) { failed.Add(name); continue; }
                    l.SetIDList(pidl);
                }
                else
                {
                    l.SetPath(target);
                    if (s.Args.Length > 0) l.SetArguments(Remap(s.Args, m.FromProfile));
                    var wd = Remap(s.WorkDir, m.FromProfile); if (wd.Length > 0 && Directory.Exists(wd)) l.SetWorkingDirectory(wd);
                    var ic = Remap(s.Icon, m.FromProfile);
                    if (ic.Length > 0 && File.Exists(ic)) l.SetIconLocation(ic, s.IconIndex);   // otherwise Windows shows the target's own icon
                }
                if (s.Description.Length > 0) l.SetDescription(s.Description.Length > 250 ? s.Description.Substring(0, 250) : s.Description);
                l.SetShowCmd(s.ShowCmd is 1 or 3 or 7 ? s.ShowCmd : 1);
                ((IPersistFile)o).Save(file, true);
                created++; log.Files.Add(file);
            }
            catch { failed.Add(name); }
            finally { if (pidl != IntPtr.Zero) ILFree(pidl); if (o != null) { try { Marshal.FinalReleaseComObject(o); } catch { } } }
        }

        foreach (var u in m.UrlFiles)
        {
            var n = SafeName(u); if (n.Length == 0 || !n.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) continue;
            var src = Path.Combine(packageDir, "Urls", n); var dst = Path.Combine(desk, n);
            try { if (File.Exists(src) && !File.Exists(dst)) { File.Copy(src, dst, false); urls++; log.Files.Add(dst); } } catch { failed.Add(n); }
        }

        bool set = false; string wnote = "";
        if (wallpaper)
        {
            try { Directory.CreateDirectory(LocalFolder); } catch { }
            if (!log.HasPrevious) SavePreviousWallpapers(log);
            (set, wnote) = SetWallpapers(m, packageDir);
        }
        SaveLog(log);

        int moved = 0;
        if (icons && m.Icons.Count > 0) { try { moved = PlaceIcons(m); } catch { } }
        return new Result(created, urls, set, wnote, failed, moved);
    }

    // the wallpapers as they are now, copied into the local folder, so "Undo" can bring them back
    static void SavePreviousWallpapers(AppliedLog log)
    {
        try
        {
            var mons = ReadMonitors(out int pos);
            foreach (var (idx, path, _, _) in mons)
            {
                var fn = CopyPicture(path, LocalFolder, "previous_" + idx);
                if (fn.Length > 0) log.Previous.Add(new PrevWallpaper { Index = idx, File = fn });
            }
            if (log.Previous.Count == 0) { var fn = CopyPicture(CurrentWallpaperPath() ?? "", LocalFolder, "previous_0"); if (fn.Length > 0) log.Previous.Add(new PrevWallpaper { Index = 0, File = fn }); }
            log.PreviousPosition = pos;
            log.HasPrevious = log.Previous.Count > 0;
        }
        catch { }
    }

    // per monitor with Windows' IDesktopWallpaper; when that is not available, the old single picture with SystemParametersInfo
    static (bool set, string note) SetWallpapers(Manifest m, string packageDir)
    {
        var local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // package file name -> checked copy in the local folder
        foreach (var f in PictureFiles(m))
        {
            var src = Path.Combine(packageDir, SafeName(f));
            if (!File.Exists(src)) continue;
            var ext = WallpaperExt(ReadHead(src)); if (ext.Length == 0) continue;
            try { var dst = Path.Combine(LocalFolder, "wallpaper_" + local.Count + ext); File.Copy(src, dst, true); local[f] = dst; } catch { }
        }
        if (local.Count == 0) return (false, "No usable wallpaper picture in the package (jpg, png or bmp).");
        string first = local.Values.First();
        int position = m.Position >= 0 ? m.Position : PositionFromStyle(m.WallpaperStyle, m.TileWallpaper);

        object? o = null;
        try
        {
            o = new DesktopWallpaperCoClass(); var dw = (IDesktopWallpaper)o;
            uint n = dw.GetMonitorDevicePathCount();
            for (uint i = 0; i < n; i++)
            {
                var mw = m.Monitors.FirstOrDefault(x => x.Index == (int)i);
                string? pic = mw != null && local.TryGetValue(mw.File, out var p1) ? p1 : null;
                pic ??= m.WallpaperFile.Length > 0 && local.TryGetValue(m.WallpaperFile, out var p2) ? p2 : first;   // a monitor the old laptop did not have gets the main picture
                dw.SetWallpaper(dw.GetMonitorDevicePathAt(i), pic);
            }
            try { dw.SetPosition(position is >= 0 and <= 5 ? position : 4); } catch { }
            return (true, "");
        }
        catch { }
        finally { if (o != null) { try { Marshal.FinalReleaseComObject(o); } catch { } } }

        try
        {
            int style = m.WallpaperStyle is 0 or 2 or 6 or 10 or 22 ? m.WallpaperStyle : 10, tile = m.TileWallpaper == 1 ? 1 : 0;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true))
            { k?.SetValue("WallpaperStyle", style.ToString()); k?.SetValue("TileWallpaper", tile.ToString()); }
            return SpiSetString(SPI_SETDESKWALLPAPER, 0, first, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE) ? (true, "") : (false, "Windows did not accept the wallpaper.");
        }
        catch (Exception ex) { return (false, "Could not set the wallpaper: " + ex.Message); }
    }

    // Undo: the earlier wallpapers come back and the shortcuts, links and Desktop items Move It added go to the Recycle Bin (only the ones that are still there).
    // Icon positions are not undone (Windows has no earlier state to return to).
    public static (int removed, bool wallpaperBack) Undo()
    {
        var log = LoadLog(); int removed = 0; bool back = false;
        var ex = log.Files.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ex.Count > 0) { try { if (RecycleBin.Delete(ex)) removed = ex.Count; } catch { } }
        if (log.HasPrevious)
        {
            object? o = null;
            try
            {
                o = new DesktopWallpaperCoClass(); var dw = (IDesktopWallpaper)o;
                uint n = dw.GetMonitorDevicePathCount();
                for (uint i = 0; i < n; i++)
                {
                    var pw = log.Previous.FirstOrDefault(x => x.Index == (int)i) ?? log.Previous[0];
                    var pic = Path.Combine(LocalFolder, pw.File);
                    if (File.Exists(pic)) { dw.SetWallpaper(dw.GetMonitorDevicePathAt(i), pic); back = true; }
                }
                if (log.PreviousPosition is >= 0 and <= 5) { try { dw.SetPosition(log.PreviousPosition); } catch { } }
            }
            catch
            {
                try { var pic = Path.Combine(LocalFolder, log.Previous[0].File); if (File.Exists(pic)) back = SpiSetString(SPI_SETDESKWALLPAPER, 0, pic, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE); } catch { }
            }
            finally { if (o != null) { try { Marshal.FinalReleaseComObject(o); } catch { } } }
        }
        int settings = DesktopPersonalization.Undo();   // earlier theme / accent / taskbar / Explorer / mouse values
        try { if (File.Exists(LogPath)) File.Delete(LogPath); } catch { }
        return (removed + settings, back);
    }

    // The ordinary files and folders that were on the old Desktop arrive in <save folder>\UserData\Desktop (the "Desktop" checkbox).
    // This copies them to the real Desktop. Nothing is replaced and nothing is moved: the received copy stays where it is.
    // Shortcuts (.lnk, also inside folders) are left out here because Apply() makes them again with the right paths. What is copied goes to the undo log.
    public static (int copied, int skipped) CopyDesktopItems(string saveFolder)
    {
        int copied = 0, skipped = 0; var added = new List<string>();
        var src = Path.Combine(saveFolder, "UserData", "Desktop"); var dst = UserDesktop;
        if (!Directory.Exists(src)) return (0, 0);
        void Walk(string from, string to)
        {
            try { Directory.CreateDirectory(to); } catch { return; }
            IEnumerable<string> entries; try { entries = Directory.EnumerateFileSystemEntries(from).ToList(); } catch { return; }
            foreach (var e in entries)
            {
                var name = Path.GetFileName(e); var target = Path.Combine(to, name);
                try
                {
                    if (Directory.Exists(e)) { Walk(e, target); continue; }
                    var ext = Path.GetExtension(name);
                    if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    if (File.Exists(target)) { skipped++; continue; }
                    File.Copy(e, target, false); copied++; added.Add(target);
                }
                catch { skipped++; }
            }
        }
        Walk(src, dst);
        if (added.Count > 0) { var log = LoadLog(); log.Files.AddRange(added); SaveLog(log); }
        return (copied, skipped);
    }

    public static bool HasDesktopItems(string saveFolder)
    {
        try { var d = Path.Combine(saveFolder, "UserData", "Desktop"); return Directory.Exists(d) && Directory.EnumerateFileSystemEntries(d).Any(e => !e.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(e).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)); }
        catch { return false; }
    }
}
