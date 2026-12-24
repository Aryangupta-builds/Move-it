using System.Text.RegularExpressions;

namespace MoveIt;

// App updater, pure logic (no screen code, nothing is started): reading the table of "winget upgrade", comparing versions, checking an update afterwards.
//  - winget decides WHAT has an update. Move It only reads that list and does not invent updates of its own.
//  - A row is called a clear update only when the two version numbers can be compared and the new one is higher. Otherwise it is shown as "unclear".
//  - An output that cannot be read is never reported as "no updates".
//  - winget's table is read by column position and its hint lines by their English text. On another Windows language the table may not be found: then the answer is "could not read".

public enum VersionOrder { Unknown, Older, Same, Newer }   // of the AVAILABLE version compared with the installed one

public enum ScanReading { Rows, NoUpdates, Unreadable }

public enum UpdateCheck { Confirmed, StillOld, NotConfirmed }

public sealed record AppUpdateRow(string Name, string Id, string Version, string Available)
{
    public VersionOrder Order => AppVersion.Compare(Version, Available);
}

public sealed record AppScanResult(ScanReading Reading, List<AppUpdateRow> Rows, int Dropped, int UnknownVersionApps);

public static class AppVersion
{
    static readonly char[] Sep = { '.', '-', '+', '_', ' ' };

    /// pure (testable): is `available` newer than `installed`? Unknown when the numbers cannot be compared with confidence
    /// ("Unknown", "< 1.2", a cut-off text, no leading number, or the same numbers with different text such as "beta").
    public static VersionOrder Compare(string installed, string available)
    {
        if (!Split(installed, out var a, out var ta) || !Split(available, out var b, out var tb)) return VersionOrder.Unknown;
        int n = Math.Max(a.Count, b.Count);
        for (int i = 0; i < n; i++)
        {
            ulong x = i < a.Count ? a[i] : 0, y = i < b.Count ? b[i] : 0;
            if (x != y) return y > x ? VersionOrder.Newer : VersionOrder.Older;
        }
        return string.Equals(ta, tb, StringComparison.OrdinalIgnoreCase) ? VersionOrder.Same : VersionOrder.Unknown;
    }

    // the leading run of numbers goes to nums, the rest (text such as "beta" or "windows.1") to tail. false = not a version that can be compared
    static bool Split(string? v, out List<ulong> nums, out string tail)
    {
        nums = new(); tail = "";
        v = (v ?? "").Trim();
        if (v.Length == 0 || v[0] == '<' || v[0] == '>' || v.Contains('…') || v.Contains("...") || v.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return false;
        if (v[0] is 'v' or 'V') v = v[1..];
        var parts = v.Split(Sep, StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        for (; i < parts.Length && parts[i].All(char.IsAsciiDigit); i++)
        {
            if (parts[i].Length > 18 || !ulong.TryParse(parts[i], out var u)) return false;
            nums.Add(u);
        }
        tail = string.Join(".", parts.Skip(i));
        return nums.Count > 0;
    }
}

public static class AppUpdateScan
{
    static readonly Regex IdRx = new(@"^[A-Za-z0-9][A-Za-z0-9._+\-]*$", RegexOptions.Compiled);
    static readonly Regex UnknownRx = new(@"(\d+) package\(s\) have version numbers that cannot be determined", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // winget's own English sentences for "nothing to update". Another language never matches: that is "could not read", not "no updates".
    static readonly string[] NoUpdatePhrases = { "No installed package found", "No available upgrade found", "No newer package versions are available", "No applicable" };

    static string Cut(string l, int a, int b) { int end = (b < 0 || b > l.Length) ? l.Length : b; return a >= end ? "" : l.Substring(a, end - a).Trim(); }

    /// pure (testable): the table of "winget upgrade". Rows whose id could not be read (cut off with "…") are counted in Dropped, never silently lost.
    public static AppScanResult Parse(string? output)
    {
        output ??= "";
        var rows = new List<AppUpdateRow>(); int dropped = 0, unknown = 0;
        var um = UnknownRx.Match(output); if (um.Success) int.TryParse(um.Groups[1].Value, out unknown);
        var lines = output.Replace("\r", "").Split('\n');
        int h = Array.FindIndex(lines, l => l.Contains(" Id ") && l.Contains("Version") && l.Contains("Available"));
        if (h < 0)
            return new(NoUpdatePhrases.Any(p => output.Contains(p, StringComparison.OrdinalIgnoreCase)) ? ScanReading.NoUpdates : ScanReading.Unreadable, rows, 0, unknown);
        var head = lines[h];
        int idI = head.IndexOf(" Id ") + 1, verI = head.IndexOf("Version"), avI = head.IndexOf("Available"), srcI = head.IndexOf("Source");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = h + 2; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Trim().Length == 0 || l.Length <= avI || Regex.IsMatch(l.Trim(), @"^\d+ upgrades? available", RegexOptions.IgnoreCase)) break;
            var id = Cut(l, idI, verI);
            if (!IdRx.IsMatch(id)) { dropped++; continue; }
            if (seen.Add(id)) rows.Add(new AppUpdateRow(Cut(l, 0, idI), id, Cut(l, verI, avI), Cut(l, avI, srcI)));
        }
        return new(rows.Count > 0 ? ScanReading.Rows : dropped > 0 ? ScanReading.Unreadable : ScanReading.NoUpdates, rows, dropped, unknown);
    }

    /// pure (testable): the installed version of one package in the table of "winget list --id X --exact". null = not found or not readable.
    public static string? ListedVersion(string? output, string id)
    {
        var lines = (output ?? "").Replace("\r", "").Split('\n');
        int h = Array.FindIndex(lines, l => l.Contains(" Id ") && l.Contains("Version"));
        if (h < 0) return null;
        var head = lines[h];
        int idI = head.IndexOf(" Id ") + 1, verI = head.IndexOf("Version"), avI = head.IndexOf("Available"), srcI = head.IndexOf("Source");
        int end = avI > verI ? avI : srcI > verI ? srcI : -1;
        for (int i = h + 2; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Length <= verI) continue;
            if (!Cut(l, idI, verI).Equals(id, StringComparison.OrdinalIgnoreCase)) continue;
            var v = Cut(l, verI, end);
            return v.Length > 0 ? v : null;
        }
        return null;
    }

    /// pure (testable): after winget said "done": is the installed version now at least the offered one? Anything that cannot be read is "not confirmed", never "updated".
    public static UpdateCheck Verify(string? installedNow, string available) =>
        installedNow == null ? UpdateCheck.NotConfirmed : AppVersion.Compare(installedNow, available) switch
        {
            VersionOrder.Same or VersionOrder.Older => UpdateCheck.Confirmed,   // installed is equal to or higher than the offered version
            VersionOrder.Newer => UpdateCheck.StillOld,
            _ => UpdateCheck.NotConfirmed
        };

    /// pure (testable): the history file keeps at most `max` lines (the newest)
    public static string[] TrimHistory(string[] lines, int max) => lines.Length <= max ? lines : lines[^max..];
}
