using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MoveIt;

// Finds the files whose icon represents an installed app, so the "Auto updater for apps" list can show the real logo.
// winget's app name rarely matches Windows' own name letter for letter ("7-Zip 26.05 (x64)" vs "7-Zip 26.05 (x64 edition)"),
// so names are cleaned (version numbers, brackets, symbols removed) and compared loosely.
// Candidates, best first: the DisplayIcon of the uninstall entry, the program's own .exe in its install folder, a Start Menu shortcut.
// Uninstallers (unins000.exe, msiexec) are tried last, because their icon is often not the app's logo.
static class AppIconIndex
{
    sealed record Entry(string Key, string? Icon, int IconIndex, string? Folder);
    static List<Entry>? entries;
    static readonly object gate = new();

    public static string Clean(string s)
    {
        s = Regex.Replace(s ?? "", @"\([^)]*\)", " ");
        s = Regex.Replace(s, @"\bv?\d+([._]\d+)+\b", " ");
        s = Regex.Replace(s, @"\b(x64|x86|64-bit|32-bit|edition|version)\b", " ", RegexOptions.IgnoreCase);
        return Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]", "");
    }

    static readonly string[] IconExt = { ".exe", ".dll", ".ico", ".icl", ".cpl", ".scr", ".lnk" };

    // DisplayIcon looks like  "C:\Program Files\App\app.exe",0   or   C:\x\app.exe,-101   or just a path
    static (string? Path, int Index) ParseIcon(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, 0);
        var m = Regex.Match(raw.Trim(), @"^\s*""?(?<p>.*?)""?\s*(,\s*(?<i>-?\d+))?\s*$");
        if (!m.Success) return (null, 0);
        var p = Environment.ExpandEnvironmentVariables(m.Groups["p"].Value.Trim().Trim('"'));
        int idx = 0; if (m.Groups["i"].Success) int.TryParse(m.Groups["i"].Value, out idx);
        try { if (!File.Exists(p) || !IconExt.Contains(Path.GetExtension(p).ToLowerInvariant())) return (null, 0); }
        catch { return (null, 0); }
        return (p, idx);
    }

    static bool Uninstaller(string path)
    {
        var n = Path.GetFileName(path);
        return n.StartsWith("unins", StringComparison.OrdinalIgnoreCase) || n.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
            || n.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || n.Equals("installer.exe", StringComparison.OrdinalIgnoreCase);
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
                            var (icon, idx) = ParseIcon(a!.GetValue("DisplayIcon") as string);
                            var folder = (a.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                            list.Add(new Entry(Clean(dn), icon, idx, Directory.Exists(folder) ? folder : null));
                        }
                        catch { }
                    }
                }
                catch { }
            }
        // MSI products (Apple Mobile Device Support, drivers ...): the installer keeps each product's icon here, even when the uninstall entry has no DisplayIcon
        foreach (var (hive, sub) in new[] { (Registry.LocalMachine, @"SOFTWARE\Classes\Installer\Products"), (Registry.CurrentUser, @"SOFTWARE\Microsoft\Installer\Products") })
        {
            try
            {
                using var root = hive.OpenSubKey(sub); if (root == null) continue;
                foreach (var sk in root.GetSubKeyNames())
                {
                    try
                    {
                        using var a = root.OpenSubKey(sk);
                        var pn = a?.GetValue("ProductName") as string; if (string.IsNullOrWhiteSpace(pn)) continue;
                        var (icon, idx) = ParseIcon(a!.GetValue("ProductIcon") as string);
                        if (icon != null) list.Add(new Entry(Clean(pn), icon, idx, null));
                    }
                    catch { }
                }
            }
            catch { }
        }
        // Start Menu shortcuts: the shell shows the icon of the program they point to (also works for apps that are not in the list above)
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    var nm = Path.GetFileNameWithoutExtension(f);
                    if (nm.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || nm.Contains("readme", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new Entry(Clean(nm), f, 0, null));
                }
            }
            catch { }
        }
        return list;
    }

    // exe files in the install folder, the one named like the app first; helper programs and uninstallers are left out
    static List<string> ExesIn(string folder, string key)
    {
        try
        {
            var exes = Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true })
                .Where(f => !Uninstaller(f) && !Path.GetFileName(f).Contains("update", StringComparison.OrdinalIgnoreCase)).ToList();
            return exes.OrderBy(f => Clean(Path.GetFileNameWithoutExtension(f)) == key ? 0 : 1).Take(2).ToList();
        }
        catch { return new List<string>(); }
    }

    static IEnumerable<Entry> Hits(List<Entry> all, string key)
    {
        if (key.Length < 2) return Enumerable.Empty<Entry>();
        // exact name first, then one name inside the other (at least 4 letters, so "go" does not match everything)
        return all.Where(e => e.Key == key)
            .Concat(all.Where(e => e.Key != key && e.Key.Length >= 4 && key.Length >= 4 && (e.Key.Contains(key) || key.Contains(e.Key))).OrderBy(e => Math.Abs(e.Key.Length - key.Length)));
    }

    /// <summary>Files (with icon number) whose icon can stand for the app, best first. Empty when the app is not found on this PC.</summary>
    public static List<(string Path, int Index)> Candidates(string appName, string packageId)
    {
        List<Entry> all;
        lock (gate) { entries ??= Build(); all = entries; }
        // name as winget shows it, then the last part of the package id ("Git.Git" -> "git"), then the whole id ("Anthropic Claude")
        var tail = (packageId ?? "").Split('.').LastOrDefault() ?? "";
        var keys = new[] { Clean(appName), Clean(tail), Clean((packageId ?? "").Replace(".", " ")) }.Where(k => k.Length >= 2).Distinct().ToList();
        var good = new List<(string, int)>(); var weak = new List<(string, int)>();
        foreach (var key in keys)
            foreach (var h in Hits(all, key).Take(4))
            {
                if (h.Icon != null) (Uninstaller(h.Icon) ? weak : good).Add((h.Icon, h.IconIndex));
                if (h.Folder != null) foreach (var exe in ExesIn(h.Folder, key)) good.Add((exe, 0));
            }
        // last resort: another entry of the same maker ("spacedesk Console" for "spacedesk Windows DRIVER"). First word of the name, 5+ letters,
        // and never a word that many unrelated apps share (this short list is the only hard-coded part).
        var vendor = new List<(string, int)>();
        if (good.Count == 0 && weak.Count == 0)
        {
            var word = Clean((appName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "");
            if (word.Length >= 5 && !new[] { "microsoft", "windows", "google" }.Contains(word))
                foreach (var h in all.Where(e => e.Icon != null && e.Key.StartsWith(word)).Take(3)) vendor.Add((h.Icon!, h.IconIndex));
        }
        return good.Concat(weak).Concat(vendor).Distinct().Take(6).ToList();
    }
}
