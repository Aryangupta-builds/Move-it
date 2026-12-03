using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MoveIt;

// Finds the icon file of an installed app so the "Auto updater for apps" list can show the real logo.
// winget's app name rarely matches Windows' own name letter for letter ("7-Zip 26.05 (x64)" vs "7-Zip 26.05 (x64 edition)"),
// so names are cleaned (version numbers, brackets, symbols removed) and compared loosely.
// Sources, in this order: DisplayIcon of the uninstall entry, the .exe in its install folder, a Start Menu shortcut.
static class AppIconIndex
{
    sealed record Entry(string Key, string? Icon, string? Folder);
    static List<Entry>? entries;
    static readonly object gate = new();

    public static string Clean(string s)
    {
        s = Regex.Replace(s ?? "", @"\([^)]*\)", " ");
        s = Regex.Replace(s, @"\bv?\d+([._]\d+)+\b", " ");
        s = Regex.Replace(s, @"\b(x64|x86|64-bit|32-bit|edition|version)\b", " ", RegexOptions.IgnoreCase);
        return Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]", "");
    }

    static string? Fix(string? p)
    {
        if (string.IsNullOrWhiteSpace(p)) return null;
        p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
        int comma = p.LastIndexOf(','); if (comma > 3) p = p.Substring(0, comma).Trim('"');
        return File.Exists(p) ? p : null;
    }

    static List<Entry> Build()
    {
        var list = new List<Entry>();
        string[] keys = { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" };
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            foreach (var k in keys)
            {
                try
                {
                    using var root = hive.OpenSubKey(k); if (root == null) continue;
                    foreach (var sub in root.GetSubKeyNames())
                    {
                        try
                        {
                            using var a = root.OpenSubKey(sub);
                            var dn = a?.GetValue("DisplayName") as string; if (string.IsNullOrWhiteSpace(dn)) continue;
                            var icon = Fix(a!.GetValue("DisplayIcon") as string);
                            var folder = (a.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                            list.Add(new Entry(Clean(dn), icon, Directory.Exists(folder) ? folder : null));
                        }
                        catch { }
                    }
                }
                catch { }
            }
        // Start Menu shortcuts: their own thumbnail is the app icon (also works for many Store apps that are not in the list above)
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                    list.Add(new Entry(Clean(Path.GetFileNameWithoutExtension(f)), f, null));
            }
            catch { }
        }
        return list;
    }

    static string? ExeIn(string folder, string key)
    {
        try
        {
            var exes = Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true })
                .Where(f => !Path.GetFileName(f).StartsWith("unins", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).Contains("update", StringComparison.OrdinalIgnoreCase)).ToList();
            return exes.FirstOrDefault(f => Clean(Path.GetFileNameWithoutExtension(f)) == key) ?? exes.FirstOrDefault();
        }
        catch { return null; }
    }

    /// path of a file whose icon represents the app (an .exe, .ico or a .lnk), or null
    public static string? Find(string appName)
    {
        List<Entry> all;
        lock (gate) { entries ??= Build(); all = entries; }
        var key = Clean(appName); if (key.Length < 2) return null;
        // exact name first, then one name inside the other (at least 4 letters, so "go" does not match everything)
        var hits = all.Where(e => e.Key == key).Concat(all.Where(e => e.Key != key && e.Key.Length >= 4 && key.Length >= 4 && (e.Key.Contains(key) || key.Contains(e.Key))).OrderBy(e => Math.Abs(e.Key.Length - key.Length)));
        foreach (var h in hits)
        {
            if (h.Icon != null) return h.Icon;
            if (h.Folder != null) { var exe = ExeIn(h.Folder, key); if (exe != null) return exe; }
        }
        return null;
    }

    /// like Find(name), then tries the winget package id too ("Git.Git" -> "git", "Anthropic.Claude" -> "claude"), because winget's display name often differs from Windows' own
    public static string? Find(string appName, string packageId)
    {
        var p = Find(appName); if (p != null) return p;
        var tail = (packageId ?? "").Split('.').LastOrDefault() ?? "";
        if (Clean(tail).Length >= 3) { p = Find(tail); if (p != null) return p; }
        var joined = (packageId ?? "").Replace(".", " ");
        return Clean(joined).Length >= 3 ? Find(joined) : null;
    }
}
