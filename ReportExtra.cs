namespace MoveIt;

// Spec 24: reports for receive, queue, and cancelled or failed sends. Names and counts only, never file contents.
public sealed partial class MainWindow
{
    static void SaveSimpleReport(string kind, string from, string to, DateTime start, int selected, int? ok, int? failed, int? skipped, long bytes, string status, IEnumerable<string>? problems = null, string? extra = null)
    {
        static string N(int? v) => v?.ToString() ?? "Not available";
        static string Dur(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min {t.Seconds} s" : t.TotalMinutes >= 1 ? $"{t.Minutes} min {t.Seconds} s" : $"{Math.Max(0, t.Seconds)} s";
        static string Speed(long b, TimeSpan t) => b > 0 && t.TotalSeconds >= 1 ? $"Average speed: {AppInfo.Fmt((long)(b / t.TotalSeconds))}/s (whole transfer, includes waiting)\n" : "";
        var text = $"Move It {AppInfo.Version} - {kind} report\nFrom: {from}\nTo: {to}\nMethod: Local network (TCP)\nStarted: {start:yyyy-MM-dd HH:mm:ss}\nFinished: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n" +
                   $"Duration: {Dur(DateTime.Now - start)}\n{Speed(bytes, DateTime.Now - start)}Selected: {selected}\nSuccessful: {N(ok)}\nFailed: {N(failed)}\nSkipped: {N(skipped)}\nSelected data: {AppInfo.Fmt(bytes)}\nFinal status: {status}\n";
        var list = problems?.Take(200).ToList();
        if (list is { Count: > 0 }) text += "\nProblems:\n - " + string.Join("\n - ", list) + "\n";
        if (!string.IsNullOrWhiteSpace(extra)) text += "\nPhone speed check:\n" + extra.Trim() + "\n";
        ReportStore.Save(text);
    }
}
