namespace MoveIt;

// Self-check for the Phase 12 rules (AppsRestore.cs). Pure logic: ids from the other laptop are checked, the apps.json list is read, app settings never leave their own folder.
public static partial class SelfTest
{
    static string? AppRulesCheck(string tmp)
    {
        if (!Winget.ValidId("Mozilla.Firefox") || !Winget.ValidId("Notepad++.Notepad++")) return "a normal winget id was refused";
        foreach (var bad in new[] { "x & calc", "a b", "..\\x", "id;rm", "-h", "", "a\"b" }) if (Winget.ValidId(bad)) return "an unsafe id was accepted: " + bad;
        var js = Path.Combine(tmp, "apps-test.json");
        File.WriteAllText(js, "{\"Sources\":[{\"Packages\":[{\"PackageIdentifier\":\"Mozilla.Firefox\"},{\"PackageIdentifier\":\"x & calc\"},{\"PackageIdentifier\":\"mozilla.firefox\"}],\"SourceDetails\":{\"Name\":\"winget\"}},{\"Packages\":[{\"PackageIdentifier\":\"9NBLGGH4NNS1\"}],\"SourceDetails\":{\"Name\":\"msstore\"}}]}");
        var ids = Winget.ParseIds(js, out var other);
        if (ids.Count != 1 || ids[0] != "Mozilla.Firefox") return "apps.json was read as " + string.Join(",", ids);
        if (other != 2) return "other sources counted as " + other + ", expected 2";
        // the old laptop's folder: an app settings file is found, but only where the catalog says
        var recv = Path.Combine(tmp, "recv-apps"); Directory.CreateDirectory(Path.Combine(recv, "AppSettings"));
        var git = Path.Combine(recv, "AppSettings", "Git"); Directory.CreateDirectory(git);
        File.WriteAllText(Path.Combine(git, ".gitconfig"), "[user]\n name = A\n[credential]\n password = secret\n");
        var plan = AppSettingsRestore.Plan(recv, new List<AppEntry> { new("Git", "2.45", "x") });
        var g = plan.FirstOrDefault(x => x.App.Key == "git");
        if (g == null) return "the Git settings file was not found";
        if (g.Skip == null || !g.Skip.Contains("password")) return "a .gitconfig with a password must be left out, reason: " + g.Skip;
        if (!AppLimits.Build(new List<AppEntry> { new("NordVPN", "1", "x") }).Any(x => x.Title.StartsWith("VPN"))) return "VPN app was not listed as 'cannot move'";
        return null;
    }
}
