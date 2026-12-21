using System.Text.RegularExpressions;
namespace MoveIt;

// "Report a problem": sent only when the person presses Send, to the report Worker (tools/report-worker).
// From crash.log only the exception type and Move It's own method names are taken: never messages, paths, names or IDs.
public static class ProblemReport
{
    // The deployed Worker address. Empty = not set up yet.
    public const string Endpoint = "";

    public static string Summarize(string log)
    {
        var entries = Regex.Split(log ?? "", @"(?m)^(?=\[\d{4}-\d\d-\d\d )");
        var last = entries.LastOrDefault(e => e.Trim().Length > 0) ?? "";
        var type = Regex.Match(last, @"(?m)^([A-Za-z_][\w.]*(?:Exception|Error))\b").Groups[1].Value;
        if (type.Length == 0) return "";
        var frames = Regex.Matches(last, @"(?m)^\s*at (MoveIt\.[\w.<>+`]+)\(").Select(m => m.Groups[1].Value).Take(8);
        return string.Join("\n", frames.Select(f => "at " + f).Prepend(type));
    }
}
