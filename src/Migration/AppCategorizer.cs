namespace MoveIt;

// Sorts the old laptop's apps into the three groups the migration shows (pure logic, no winget call, no file access):
//   AutoInstallable  winget packages (incl. winget "portable" packages) and Microsoft Store apps; other desktop apps are listed here too
//                    but marked Unchecked until the official source (winget) has answered (see Software page "Check the official source").
//   Portable         apps that live in the user's own folder (Scoop): Move It never copies Program Files, so these are reinstalled by name.
//   ManualAction     apps that need a licence key, an account sign-in or their own installer (Office, Adobe, VPN, antivirus, drivers...): with what to do.
// InstallPriority orders the reinstall queue: browsers first, then productivity, developer tools, everything else, game launchers last.
// Written, NOT compiled, NOT tested.
public enum AppCategory { AutoInstallable, Portable, ManualAction }
public sealed record CategorizedApp(AppEntry App, AppCategory Category, bool Verified, int Priority, string Todo);

public static class AppCategorizer
{
    static readonly string[] Browsers = { "Chrome", "Edge", "Firefox", "Brave", "Opera", "Vivaldi" };
    static readonly string[] Productivity = { "Notepad++", "7-Zip", "VLC", "Zoom", "Slack", "Teams", "Adobe Acrobat", "Foxit", "Sumatra", "LibreOffice", "OneDrive", "Dropbox", "Obsidian", "Notion" };
    static readonly string[] Dev = { "Visual Studio Code", "Git", "Python", "Node", "Docker", "JetBrains", "PowerToys", "Windows Terminal", "PuTTY", "WinSCP" };
    static readonly string[] Games = { "Steam", "Epic Games", "EA app", "Ubisoft", "Battle.net", "GOG" };

    public static int InstallPriority(AppEntry a)
    {
        bool Has(string[] w) => w.Any(x => a.Name.Contains(x, StringComparison.OrdinalIgnoreCase));
        return Has(Browsers) ? 0 : Has(Productivity) ? 1 : Has(Dev) ? 2 : Has(Games) ? 4 : 3;
    }

    public static CategorizedApp Categorize(AppEntry a)
    {
        int pr = InstallPriority(a);
        var limit = AppLimits.NoteFor(a);
        if (limit != null) return new(a, AppCategory.ManualAction, true, pr, limit.Todo);
        if (a.Kind == AppInventory.Msix) return new(a, AppCategory.AutoInstallable, a.Source == "Microsoft Store", pr, "Install from the Microsoft Store with the same account.");
        if (a.Kind == AppInventory.Portable && a.Source.Equals("Scoop", StringComparison.OrdinalIgnoreCase))
            return new(a, AppCategory.Portable, true, pr, "Reinstall with Scoop (scoop install " + a.Name + ") or copy its folder from the old laptop yourself.");
        if (a.Kind == AppInventory.Portable) return new(a, AppCategory.AutoInstallable, true, pr, "Installed again by winget.");
        if (a.Source is "Steam") return new(a, AppCategory.ManualAction, true, pr, "Install from Steam; games are downloaded again.");
        return new(a, AppCategory.AutoInstallable, false, pr, "Look it up in winget; if it is not there, use the publisher's website.");
    }

    public static List<CategorizedApp> Sort(IEnumerable<AppEntry> apps) =>
        apps.Select(Categorize).OrderBy(c => c.Priority).ThenBy(c => c.App.Name, StringComparer.OrdinalIgnoreCase).ToList();

    // the queue is installed in small batches so progress, pause and retry work per batch
    public static List<List<CategorizedApp>> Batches(IEnumerable<CategorizedApp> sorted, int size = 5) =>
        sorted.Where(c => c.Category == AppCategory.AutoInstallable).Select((c, i) => (c, i)).GroupBy(x => x.i / Math.Max(1, size)).Select(g => g.Select(x => x.c).ToList()).ToList();

    public static string Summary(List<CategorizedApp> l) =>
        $"{l.Count(c => c.Category == AppCategory.AutoInstallable)} can be installed automatically, {l.Count(c => c.Category == AppCategory.Portable)} portable, {l.Count(c => c.Category == AppCategory.ManualAction)} need a manual step.";

    public static string Label(CategorizedApp c) => c.Category switch
    {
        AppCategory.AutoInstallable => c.Verified ? "Auto-install" : "Auto-install (to be checked)",
        AppCategory.Portable => "Portable",
        _ => "Manual step"
    };
}
