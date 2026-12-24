namespace MoveIt;

// Self-check for the app updater (AppUpdateScan.cs). Pure text and number logic: nothing is started, installed or updated, no administrator rights are needed.
// BEHAVIOURAL: the real functions are called with fixed inputs. It does not prove what a real winget prints on a real PC (the table below is built to look like it).
public static partial class SelfTest
{
    static string? AppUpdaterCheck()
    {
        foreach (var (inst, av, want) in new[]
        {
            ("2.40.0", "2.45.1", VersionOrder.Newer), ("1.0", "1.0.0", VersionOrder.Same), ("2.45.1", "2.40.0", VersionOrder.Older), ("9.9", "10.0", VersionOrder.Newer),
            ("1.2.3", "1.2.3.4", VersionOrder.Newer), ("2.45.1.windows.1", "2.46.0.windows.1", VersionOrder.Newer), ("v1.5", "1.5", VersionOrder.Same),
            ("Unknown", "1.0", VersionOrder.Unknown), ("< 1.2", "1.3", VersionOrder.Unknown), ("1.0-beta", "1.0", VersionOrder.Unknown), ("abc", "1.0", VersionOrder.Unknown), ("", "1.0", VersionOrder.Unknown)
        })
            if (AppVersion.Compare(inst, av) != want) return $"version compare {inst} -> {av} gave {AppVersion.Compare(inst, av)}, expected {want}";

        static string Line(string n, string id, string v, string a, string s) => n.PadRight(20) + id.PadRight(24) + v.PadRight(12) + a.PadRight(12) + s;
        var table = string.Join("\n", new[]
        {
            Line("Name", "Id", "Version", "Available", "Source"), new string('-', 80),
            Line("Git", "Git.Git", "2.40.0", "2.45.1", "winget"), Line("Odd", "Odd.App", "Unknown", "1.0", "winget"), Line("Same", "Same.App", "1.0", "1.0.0", "winget"),
            Line("Cut off", "Some.Very.Long.Pack\u2026", "1.0", "2.0", "winget"), Line("Git", "git.git", "2.40.0", "2.45.1", "winget"),
            "", "4 upgrades available.", "2 package(s) have version numbers that cannot be determined. Use --include-unknown to see all results."
        });
        var scan = AppUpdateScan.Parse(table);
        if (scan.Reading != ScanReading.Rows || scan.Rows.Count != 3) return "the update table was not read (rows: " + scan.Rows.Count + ")";
        if (scan.Dropped != 1 || scan.UnknownVersionApps != 2) return "a cut-off row or the unknown-version hint was not counted";
        if (scan.Rows[0].Id != "Git.Git" || scan.Rows[0].Version != "2.40.0" || scan.Rows[0].Available != "2.45.1" || scan.Rows[0].Order != VersionOrder.Newer) return "the first row was read wrongly";
        if (scan.Rows[1].Order != VersionOrder.Unknown || scan.Rows[2].Order != VersionOrder.Same) return "an unclear row was called a clear update";

        if (AppUpdateScan.Parse("No installed package found matching input criteria.").Reading != ScanReading.NoUpdates) return "the known no-update sentence was not understood";
        if (AppUpdateScan.Parse("").Reading != ScanReading.Unreadable || AppUpdateScan.Parse("Keine Updates gefunden oder ein Fehler.").Reading != ScanReading.Unreadable) return "unreadable output was called 'no updates'";
        if (AppUpdateScan.Parse(Line("Name", "Id", "Version", "Available", "Source") + "\n" + new string('-', 80) + "\n" + Line("Cut", "Long.Id.Here\u2026", "1", "2", "winget")).Reading != ScanReading.Unreadable) return "a table with only unreadable rows was called 'no updates'";

        var listed = string.Join("\n", new[] { Line("Name", "Id", "Version", "Source", ""), new string('-', 70), Line("Git", "Git.Git", "2.45.1", "winget", "") });
        if (AppUpdateScan.ListedVersion(listed, "git.git") != "2.45.1" || AppUpdateScan.ListedVersion(listed, "Nope.App") != null || AppUpdateScan.ListedVersion("garbage", "Git.Git") != null) return "the installed version was not read back correctly";

        if (AppUpdateScan.Verify("2.45.1", "2.45.1") != UpdateCheck.Confirmed || AppUpdateScan.Verify("2.46.0", "2.45.1") != UpdateCheck.Confirmed) return "a reached version was not confirmed";
        if (AppUpdateScan.Verify("2.40.0", "2.45.1") != UpdateCheck.StillOld) return "an app that did not change was called updated";
        if (AppUpdateScan.Verify(null, "2.45.1") != UpdateCheck.NotConfirmed || AppUpdateScan.Verify("Unknown", "2.45.1") != UpdateCheck.NotConfirmed) return "an unreadable version was called updated";
        var lines = Enumerable.Range(0, 2000).Select(i => "line " + i).ToArray();
        var kept = AppUpdateScan.TrimHistory(lines, 1000);
        if (kept.Length != 1000 || kept[^1] != "line 1999" || AppUpdateScan.TrimHistory(lines[..10], 1000).Length != 10) return "the update history is not trimmed to the newest lines";
        return null;
    }
}
