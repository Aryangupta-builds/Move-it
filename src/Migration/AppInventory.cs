using System.Text.Json;
using Microsoft.Win32;

namespace MoveIt;

// The apps on this PC, read only (same in both editions, no administrator, no winget): desktop (Win32) entries from the registry,
// MSIX / Microsoft Store packages of this user, and Scoop's portable apps. Portable apps that register nowhere cannot be found reliably.
// Update availability is deliberately not guessed here: an app is never called outdated without an official source saying so.
public static class AppInventory
{
    public const string Win32 = "Win32", Msix = "MSIX", Portable = "Portable";

    public static List<AppEntry> Read(bool includeSystemComponents = false)
    {
        var rows = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        ReadRegistry(rows, includeSystemComponents);
        ReadPackages(rows);
        ReadScoop(rows);
        return rows.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static void ReadRegistry(Dictionary<string, AppEntry> rows, bool includeSystemComponents)
    {
        foreach (var (hive, path) in new[] {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall") })
        {
            try
            {
                using var k = hive.OpenSubKey(path); if (k == null) continue;
                foreach (var n in k.GetSubKeyNames())
                {
                    try
                    {
                        using var sk = k.OpenSubKey(n);
                        if (sk?.GetValue("DisplayName") is not string name || name.Trim() == "") continue;
                        if (!includeSystemComponents && sk.GetValue("SystemComponent") is int sc && sc == 1) continue;
                        var (kind, source) = Classify(n, sk.GetValue("WinGetPackageIdentifier") is string, sk.GetValue("WindowsInstaller") is int wi && wi == 1);
                        rows[name.Trim()] = new AppEntry(name.Trim(), sk.GetValue("DisplayVersion") as string ?? "", sk.GetValue("Publisher") as string ?? "", kind, source);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    /// pure (testable): package type and install source of one uninstall entry. An empty source means "not known".
    public static (string Kind, string Source) Classify(string keyName, bool hasWingetId, bool msi)
    {
        if (hasWingetId) return (Portable, "winget");   // winget writes this value for the portable packages it installs
        if (keyName.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase)) return (Win32, "Steam");
        return (Win32, msi ? "MSI installer" : "");
    }

    static void ReadPackages(Dictionary<string, AppEntry> rows)
    {
        try
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            foreach (var p in pm.FindPackagesForUser(""))   // "" = the signed-in user
            {
                try   // one broken package must not hide the others
                {
                    if (p.IsFramework || p.IsResourcePackage || p.IsBundle || p.IsOptional) continue;
                    if (p.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System) continue;   // parts of Windows itself
                    var name = p.DisplayName?.Trim() ?? "";
                    if (name == "" || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) || rows.ContainsKey(name)) continue;
                    var v = p.Id.Version;
                    var source = p.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.Store ? "Microsoft Store" : "";
                    rows[name] = new AppEntry(name, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", p.PublisherDisplayName ?? "", Msix, source);
                }
                catch { }
            }
        }
        catch { }
    }

    static void ReadScoop(Dictionary<string, AppEntry> rows)
    {
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps");
            if (!Directory.Exists(root)) return;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(dir);
                if (name.Equals("scoop", StringComparison.OrdinalIgnoreCase) || rows.ContainsKey(name)) continue;
                var version = "";
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "current", "manifest.json")));
                    if (doc.RootElement.TryGetProperty("version", out var v)) version = v.GetString() ?? "";
                }
                catch { }
                rows[name] = new AppEntry(name, version, "", Portable, "Scoop");
            }
        }
        catch { }
    }

    /// one line of installed_apps.txt: "name  |  version  |  publisher  |  type  |  source" (older Move It reads the first three)
    public static string Line(AppEntry a) => string.Join("  |  ", new[] { a.Name, a.Version, a.Publisher, a.Kind, a.Source }.Select(x => x.Replace('|', '/')));
}
