using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MoveIt;

// Safe Windows personalization for a laptop-to-laptop migration, next to the wallpaper and shortcuts of DesktopLook.cs.
//
// ONLY a fixed allow-list of current-user (HKCU) values is ever read or written: dark/light theme, transparency, accent colour,
// taskbar alignment (Windows 11), File Explorer's "show file extensions" / "show hidden files", mouse pointer speed and wheel scroll lines.
// No administrator rights, no HKLM, no policies, nothing that holds a credential. The package comes from another PC, so on the new laptop
// every incoming value is matched against the allow-list again and range-checked; anything else is ignored.
//
// OLD laptop (read only): Capture() / WriteTo(dir) puts personalization.json into the DesktopLook package folder (it travels with that category).
// NEW laptop: Apply() first writes the earlier value of every setting it will change to an undo file (%LocalAppData%\MoveIt\DesktopLook\personalization-undo.json),
//   then changes it. Undo() puts every earlier value back (or removes a value that did not exist). Called by DesktopLook.Undo(), so "Undo desktop look" is one click.
// Some changes show at once, some after File Explorer is reopened or the person signs out: Result.NeedsSignOut says so (Explorer is never restarted by Move It).
// Written, NOT compiled, NOT tested.
public static class DesktopPersonalization
{
    public const string FileName = "personalization.json";
    public const string GTheme = "Theme", GAccent = "Accent color", GTaskbar = "Taskbar", GExplorer = "File Explorer", GMouse = "Mouse and scrolling";
    public static readonly string[] Groups = { GTheme, GAccent, GTaskbar, GExplorer, GMouse };

    enum Kind { DWord, Str }
    sealed record Entry(string Group, string Path, string Name, Kind Kind, long Min, long Max, uint Spi = 0, bool Win11Only = false);

    const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string Dwm = @"Software\Microsoft\Windows\DWM";
    const uint SPI_SETMOUSESPEED = 0x0071, SPI_SETWHEELSCROLLLINES = 0x0069, SPIF_UPDATE_AND_SEND = 0x3;

    // The allow-list. Adding a line here is the ONLY way another setting can ever be carried over.
    static readonly Entry[] Allowed =
    {
        new(GTheme, Personalize, "AppsUseLightTheme", Kind.DWord, 0, 1),
        new(GTheme, Personalize, "SystemUsesLightTheme", Kind.DWord, 0, 1),
        new(GTheme, Personalize, "EnableTransparency", Kind.DWord, 0, 1),
        new(GAccent, Dwm, "AccentColor", Kind.DWord, 0xFF000000L, 0xFFFFFFFFL),          // 0xAABBGGRR, alpha must be FF
        new(GAccent, Dwm, "ColorPrevalence", Kind.DWord, 0, 1),                          // accent colour on title bars
        new(GAccent, Personalize, "ColorPrevalence", Kind.DWord, 0, 1),                  // accent colour on Start and taskbar
        new(GTaskbar, Advanced, "TaskbarAl", Kind.DWord, 0, 1, Win11Only: true),         // 0 left, 1 centre
        new(GExplorer, Advanced, "HideFileExt", Kind.DWord, 0, 1),
        new(GExplorer, Advanced, "Hidden", Kind.DWord, 1, 2),                            // 1 show hidden files, 2 do not
        new(GMouse, @"Control Panel\Mouse", "MouseSensitivity", Kind.Str, 1, 20, SPI_SETMOUSESPEED),
        new(GMouse, @"Control Panel\Desktop", "WheelScrollLines", Kind.Str, 1, 100, SPI_SETWHEELSCROLLLINES),
    };

    public sealed class Item { public string Group { get; set; } = ""; public string Path { get; set; } = ""; public string Name { get; set; } = ""; public string Value { get; set; } = ""; }
    public sealed class Snapshot { public int Version { get; set; } = 1; public int FromBuild { get; set; } public List<Item> Items { get; set; } = new(); }
    public sealed class UndoLog { public List<UndoItem> Items { get; set; } = new(); }
    public sealed class UndoItem { public string Path { get; set; } = ""; public string Name { get; set; } = ""; public bool Existed { get; set; } public string Value { get; set; } = ""; }
    public sealed record Result(int Changed, List<string> Groups, bool NeedsSignOut, List<string> Notes);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string? lParam, uint flags, uint timeout, out UIntPtr result);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);

    static string LogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "DesktopLook", "personalization-undo.json");
    static bool IsWin11 => Environment.OSVersion.Version.Build >= 22000;

    // ---------------------------------------------------------------- registry helpers (HKCU only)
    static bool TryRead(Entry e, out string value)
    {
        value = "";
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(e.Path, false);
            var v = k?.GetValue(e.Name);
            if (v == null) return false;
            value = e.Kind == Kind.DWord ? unchecked((uint)Convert.ToInt32(v)).ToString() : Convert.ToString(v) ?? "";
            return true;
        }
        catch { return false; }
    }

    static bool InRange(Entry e, string s)
    {
        if (!long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n)) return false;
        if (n < e.Min || n > e.Max) return false;
        return !(e.Name == "AccentColor" && (n >> 24) != 0xFF);
    }

    static bool Write(Entry e, string value)
    {
        try
        {
            if (e.Spi != 0)   // Windows applies and stores these two itself
            {
                var n = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                return e.Spi == SPI_SETMOUSESPEED ? SystemParametersInfo(e.Spi, 0, (IntPtr)n, SPIF_UPDATE_AND_SEND) : SystemParametersInfo(e.Spi, (uint)n, IntPtr.Zero, SPIF_UPDATE_AND_SEND);
            }
            using var k = Registry.CurrentUser.CreateSubKey(e.Path, true);
            if (k == null) return false;
            if (e.Kind == Kind.DWord) k.SetValue(e.Name, unchecked((int)uint.Parse(value, System.Globalization.CultureInfo.InvariantCulture)), RegistryValueKind.DWord);
            else k.SetValue(e.Name, value, RegistryValueKind.String);
            return true;
        }
        catch { return false; }
    }

    static void Remove(Entry e) { try { using var k = Registry.CurrentUser.OpenSubKey(e.Path, true); k?.DeleteValue(e.Name, false); } catch { } }

    static void Broadcast()
    {
        try
        {
            SendMessageTimeout((IntPtr)0xFFFF, 0x001A, UIntPtr.Zero, "ImmersiveColorSet", 0x2, 2000, out _);   // WM_SETTINGCHANGE: apps re-read the theme and accent
            SendMessageTimeout((IntPtr)0xFFFF, 0x001A, UIntPtr.Zero, null, 0x2, 2000, out _);
        }
        catch { }
    }

    // ---------------------------------------------------------------- OLD laptop
    public static Snapshot Capture()
    {
        var s = new Snapshot { FromBuild = Environment.OSVersion.Version.Build };
        foreach (var e in Allowed)
        {
            if (e.Win11Only && !IsWin11) continue;
            if (TryRead(e, out var v) && InRange(e, v)) s.Items.Add(new Item { Group = e.Group, Path = e.Path, Name = e.Name, Value = v });
        }
        return s;
    }

    public static bool WriteTo(string dir)
    {
        try
        {
            var s = Capture(); if (s.Items.Count == 0) return false;
            File.WriteAllText(System.IO.Path.Combine(dir, FileName), JsonSerializer.Serialize(s, AppJsonIndented.Default.DesktopSnapshot), new UTF8Encoding(false));
            return true;
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------- NEW laptop
    public static Snapshot? Read(string packageDir)
    {
        try
        {
            var p = System.IO.Path.Combine(packageDir, FileName); var fi = new FileInfo(p);
            if (!fi.Exists || fi.Length > 256 * 1024) return null;
            var s = JsonSerializer.Deserialize(File.ReadAllText(p), AppJson.Default.DesktopSnapshot);
            return s != null && s.Version == 1 ? s : null;
        }
        catch { return null; }
    }

    static Entry? Match(Item i) => Allowed.FirstOrDefault(e => e.Path.Equals(i.Path, StringComparison.OrdinalIgnoreCase) && e.Name.Equals(i.Name, StringComparison.OrdinalIgnoreCase));

    // What would change here: allow-listed, in range, usable on this Windows, and different from what is set now.
    static List<(Entry entry, Item item)> Pending(Snapshot s, ICollection<string>? groups)
    {
        var l = new List<(Entry, Item)>();
        foreach (var it in s.Items)
        {
            var e = Match(it);
            if (e == null || (e.Win11Only && !IsWin11) || !InRange(e, it.Value)) continue;
            if (groups != null && !groups.Contains(e.Group)) continue;
            if (TryRead(e, out var now) && now == it.Value) continue;
            l.Add((e, it));
        }
        return l;
    }

    // Manual mode on Windows 11: the person picks the taskbar position, whatever the old laptop had (Windows 10 has no such setting). Same allow-listed value as a copied one: undo covers it.
    public static bool OnWin11 => IsWin11;
    public static void SetTaskbarAlignment(Snapshot s, bool centered)
    {
        s.Items.RemoveAll(i => i.Name.Equals("TaskbarAl", StringComparison.OrdinalIgnoreCase));
        s.Items.Add(new Item { Group = GTaskbar, Path = Advanced, Name = "TaskbarAl", Value = centered ? "1" : "0" });
    }

    // for the preview text: group -> number of settings that would change
    public static Dictionary<string, int> Preview(Snapshot s) => Pending(s, null).GroupBy(p => p.entry.Group).ToDictionary(g => g.Key, g => g.Count());

    public static bool CanUndo() { try { return File.Exists(LogPath); } catch { return false; } }

    // groups == null: everything (Auto mode). A list: only those groups (Manual mode). Nothing is changed when nothing is pending.
    public static Result Apply(Snapshot s, ICollection<string>? groups)
    {
        var pending = Pending(s, groups); var notes = new List<string>();
        if (pending.Count == 0) return new Result(0, new(), false, notes);

        // 1) remember the earlier values FIRST (the first value remembered for a setting is kept, so a second Apply never overwrites the original)
        UndoLog log;
        try { log = File.Exists(LogPath) ? JsonSerializer.Deserialize(File.ReadAllText(LogPath), AppJson.Default.DesktopUndoLog) ?? new() : new(); } catch { log = new(); }
        foreach (var (e, _) in pending)
            if (!log.Items.Any(u => u.Path == e.Path && u.Name == e.Name))
            { bool had = TryRead(e, out var old); log.Items.Add(new UndoItem { Path = e.Path, Name = e.Name, Existed = had, Value = old }); }
        try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath)!); File.WriteAllText(LogPath, JsonSerializer.Serialize(log, AppJson.Default.DesktopUndoLog), new UTF8Encoding(false)); }
        catch { notes.Add("Move It could not save an undo copy, so these settings were not changed."); return new Result(0, new(), false, notes); }

        // 2) change them
        int changed = 0; var done = new HashSet<string>();
        foreach (var (e, it) in pending) { if (Write(e, it.Value)) { changed++; done.Add(e.Group); } else notes.Add($"{e.Group}: one setting could not be changed."); }
        Broadcast();
        bool signOut = pending.Any(p => p.entry.Group is GTaskbar or GExplorer);
        return new Result(changed, done.ToList(), signOut, notes);
    }

    public static int Undo()
    {
        int n = 0;
        try
        {
            if (!File.Exists(LogPath)) return 0;
            var log = JsonSerializer.Deserialize(File.ReadAllText(LogPath), AppJson.Default.DesktopUndoLog) ?? new();
            foreach (var u in log.Items)
            {
                var e = Allowed.FirstOrDefault(a => a.Path == u.Path && a.Name == u.Name); if (e == null) continue;   // only allow-listed values are ever touched
                if (u.Existed) { if (InRange(e, u.Value) && Write(e, u.Value)) n++; }
                else if (e.Spi == 0) { Remove(e); n++; }
            }
            Broadcast();
            File.Delete(LogPath);
        }
        catch { }
        return n;
    }

    public static string Describe(Dictionary<string, int> preview) =>
        string.Join(", ", Groups.Where(preview.ContainsKey).Select(g => g.ToLowerInvariant()));
}
