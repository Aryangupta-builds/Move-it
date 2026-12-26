using System.Text;

namespace MoveIt;

// The Migration Report: one plain-language summary in six groups (Transferred, Verified, Skipped junk, Installed, Auto-applied, Needs a manual step).
//  - OLD laptop: Sender() builds the first three groups from numbers the migration already has; it is appended to the normal transfer report.
//  - NEW laptop: the apply steps (desktop look, Windows look, Bluetooth, ...) call Record(); OfferAfterReceive shows and saves Receiver() once at the end.
// Only counts, device and shortcut names and plain sentences are stored: no file contents, no passwords, no tokens. Written, NOT compiled, NOT tested.
public enum ReportGroup { AutoApplied, Installed, NeedsManualStep }

public sealed record MigrationSummary(int Transferred, long TransferredBytes, int Verified, int Repaired, int NotVerified, int SkippedJunk, long SkippedJunkBytes, int LeftOutForSafety, List<string> StillMissing);

public static class MigrationReport
{
    static readonly object Gate = new();
    static readonly List<(ReportGroup group, string text)> Entries = new();

    public static string Sender(MigrationSummary s)
    {
        var sb = new StringBuilder();
        sb.AppendLine("\nMigration report (this laptop)");
        sb.AppendLine($"Transferred: {s.Transferred} file(s), {AppInfo.Fmt(s.TransferredBytes)}");
        sb.AppendLine(s.Verified >= 0 ? $"Verified (SHA-256 on both laptops): {s.Verified} file(s)" + (s.Repaired > 0 ? $", {s.Repaired} sent again and fixed" : "") : "Verified: the final check did not run");
        sb.AppendLine($"Skipped junk: {s.SkippedJunk} item(s), {AppInfo.Fmt(s.SkippedJunkBytes)} (temporary files and caches that are of no use on the new laptop)");
        if (s.SkippedJunkBytes > 0) sb.AppendLine(MoveItBrain.JunkBadge(s.SkippedJunkBytes, 0, out _));
        if (s.LeftOutForSafety > 0) sb.AppendLine($"Left out for safety: {s.LeftOutForSafety} item(s) (passwords, keys, tokens, cookies)");
        sb.AppendLine(s.StillMissing.Count == 0 ? "Needs a manual step: none for the file transfer" : $"Needs a manual step: {s.StillMissing.Count} file(s) are still missing, for example {string.Join(", ", s.StillMissing.Take(5))}");
        return sb.ToString();
    }

    public static void Begin() { lock (Gate) Entries.Clear(); }

    public static void Record(ReportGroup group, string text)
    {
        var t = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (t.Length == 0) return;
        var line = t.Length > 300 ? t.Substring(0, 300) : t;
        lock (Gate) { if (Entries.Count < 500 && !Entries.Contains((group, line))) Entries.Add((group, line)); }   // a Retry reports the same app again: listed once
    }

    public static bool HasEntries { get { lock (Gate) return Entries.Count > 0; } }

    public static string Receiver()
    {
        List<(ReportGroup group, string text)> copy; lock (Gate) copy = Entries.ToList();
        var sb = new StringBuilder("Migration report (this laptop)\n");
        foreach (var (g, title, none) in new[]
        {
            (ReportGroup.Installed, "Installed", "Nothing was installed by this step."),
            (ReportGroup.AutoApplied, "Auto-applied", "Nothing was applied."),
            (ReportGroup.NeedsManualStep, "Needs a manual step", "Nothing is left for you to do here."),
        })
        {
            sb.AppendLine("\n" + title);
            var items = copy.Where(x => x.group == g).Select(x => x.text).ToList();
            if (items.Count == 0) sb.AppendLine("  " + none);
            foreach (var i in items) sb.AppendLine("  • " + i);
        }
        return sb.ToString();
    }

    public static string? SaveReceiver()
    {
        try
        {
            Directory.CreateDirectory(ReportStore.Folder);
            var p = Path.Combine(ReportStore.Folder, $"migration-report-{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            File.WriteAllText(p, Receiver(), new UTF8Encoding(false));
            return p;
        }
        catch { return null; }
    }
}
