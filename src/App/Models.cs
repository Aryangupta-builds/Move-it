using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

public record DeviceItem(string Ip, string Name, string Method = "")
{
    public string Kind => "Windows laptop";
    public string Link => string.IsNullOrEmpty(Method) || Method == "Not available" ? "Connection: checking" : Method;   // adapter kind + name only, no IP address shown
}

public class AppSettings
{
    public string Theme { get; set; } = "Default";
    public string DeviceName { get; set; } = "";
    public string SaveFolder { get; set; } = "";
    public bool OpenWhenDone { get; set; } = true;
    public bool SetupDone { get; set; } = false;
    public bool HasTransferred { get; set; } = false;   // true after the first finished send or receive: the big "More features" card on the home page then becomes a small link
    public bool ShowUtilities { get; set; } = false;    // Settings switch: off by default, so the home page shows only the three main buttons. On shows the "More" button (the Utilities page stays in Settings)
    public int UtilRev { get; set; } = 0;              // 1 = the "More" button was switched off once when it became off by default
    public bool InfoAdvanced { get; set; } = false;    // Settings > Transfer information: false = Basic (speed and time left only), true = Advanced (every detail)
    public bool MobileShare { get; set; } = true;
    public int PerfMode { get; set; } = 0;           // transfer performance profile: 0 Adaptive (default), 1 Efficiency, 2 Balanced, 3 Turbo
    public int CompressMode { get; set; } = 0;       // file compression while sending: 0 Auto (default), 1 Off, 2 Fast, 3 Balanced, 4 Strong
    public bool AutoReceiveClipboard { get; set; } = false;   // Phase 5: a clipboard item from a paired device is copied by itself only if this is on (default off: a notification with a Copy button is shown instead)
    public string LastSeenVersion { get; set; } = "";   // the version whose "What's new" the person has seen (empty = never)
    public List<string> TrustedSenders { get; set; } = new();   // laptops the person allowed with "Don't ask again": they may send without the Allow question (still needs the pairing code)
    public bool VirusCheck { get; set; } = true;     // check files for malware on this laptop before sending; a file with a finding is skipped and listed at the end. Off = faster, nothing is checked
    public bool AutoResume { get; set; } = true;     // when the connection drops: find the other laptop again (also on another route) and continue by itself. Off = the person presses "Resume interrupted transfer"
    public bool AllowPlain { get; set; } = false;    // spec 26: opt-in only: unencrypted TCP with an older MoveIt that cannot encrypt
    public int SecurityRev { get; set; } = 0;        // 1 = the old "unencrypted allowed" default has been switched off once
    public bool NoteShowFile { get; set; } = true;   // progress notification: also show the file name (false = percentage only)
    public bool SkipJunk { get; set; } = true;       // a migration leaves out junk files (temporary files, thumbnail caches, unfinished downloads)
    public bool NoteDone { get; set; } = true;       // notification when a transfer has finished
    public bool TrayEnabled { get; set; } = false;   // off by default: closing the window exits the app
    // "Automatic updates and cleaning": everything is off until the user turns it on; one switch pauses all of it
    public bool WingetConsent { get; set; } = false;   // the person agreed that Move It may use winget (asked once; the Store edition never runs winget before this)
    public bool AutoAppsOn { get; set; } = false;      // update outdated apps by itself (winget, official source)
    public bool AutoDriversOn { get; set; } = false;   // look for driver updates by itself (Windows Update); installs by itself only when Move It runs as administrator
    public bool AutoJunkOn { get; set; } = false;      // clean junk files by itself (same safe list as Clean junk files), about once a week
    public bool AutoPaused { get; set; } = false;      // stops all automatic work without losing the other choices
    public bool AutoSmart { get; set; } = true;        // true: whenever a fast network (Wi-Fi or cable, not metered) is connected; false: once a day at AutoHour
    public int AutoHour { get; set; } = 3;             // hour of the day (0-23) for the fixed time
    public int AutoDays { get; set; } = 127;           // days of the week for the automatic work: bit 0 = Sunday ... bit 6 = Saturday (127 = every day)
    public int AutoNet { get; set; } = 0;              // network for the automatic work: 0 Wi-Fi or cable (not metered), 1 only Wi-Fi (not metered), 2 only cable (not metered), 3 any connection, even metered / mobile data
    public bool AutoNotify { get; set; } = true;       // show a Windows notification for what was updated, found or cleaned
    public bool AskUpdatesOn { get; set; } = true;     // a notification asks "Update / Skip / Always update" when an app (or a maker app) has a new version. "Always update" turns AutoAppsOn on.
    public DateTime AskLast { get; set; } = DateTime.MinValue;
    public DateTime StoreUpdateLast { get; set; } = DateTime.MinValue;   // Store edition: when Move It last asked the Microsoft Store about its own update (once a day, only while Move It runs)
    public string StoreUpdateTold { get; set; } = "";                   // Store edition: the version the person was already notified about (a version is announced once)
    public List<string> SkippedUpdates { get; set; } = new();   // "<winget id>|<available version>": a skipped version is not asked about again, a newer one is
    public bool KeepBgUpdates { get; set; } = false;   // "Keep updating in the background": an update started from the app or driver updater page goes on after the page is closed
    public DateTime AutoLastApps { get; set; } = DateTime.MinValue;
    public DateTime AutoLastDrivers { get; set; } = DateTime.MinValue;
    public DateTime AutoLastJunk { get; set; } = DateTime.MinValue;
    public bool JunkRecycle { get; set; } = true;      // Clean junk files: "your call" files go to the Recycle Bin (true) or are deleted for good (false)
    public long JunkFreedTotal { get; set; } = 0;      // Clean junk files: total bytes freed so far (shown as "Freed so far")
    public bool ShareCardOn { get; set; } = true;      // Share with a link: "Copy card picture" is offered (picture card with logo and padlock or file preview)
    public bool ShareBrandOn { get; set; } = true;     // Share with a link: "Shared with MOVE IT" in front of the link when it is copied or e-mailed
    public string UpdateUrl { get; set; } = "https://api.github.com/repos/Aryangupta-builds/Move-it/releases/latest";   // only contacted when the user presses "Check for updates" in Settings > About
    public bool BrandingOn { get; set; } = true;       // ONE switch (Settings > General > MOVE IT branding): off removes Move It branding from the Excel report, the "Shared with MOVE IT" text line and the web page footer. The share CARD picture is always branded.
    public int BrandingRev { get; set; } = 0;          // 1 = the two older switches (report, link line) were merged into BrandingOn
    public bool ReportBrandOn { get; set; } = true;    // Storage manager > Export report (Excel): Move It logo, title band and footer on every sheet (off = plain report)
    public string WorkerUrl { get; set; } = LinkShare.DefaultWorker;   // no longer shown in Settings (the short link always uses LinkShare.DefaultWorker); kept only so old settings files still load.   // "Short link address": the Cloudflare Worker that shows https://<worker>/<tunnel>/<token>; empty = the app shows the old Move It link instead
}

// One row in the Send file list
public sealed class SendItem
{
    public string FullPath { get; init; } = "";
    public bool Folder { get; init; }
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public long Size { get; init; }
    public string Glyph => Folder ? "\uE8B7" : "\uE8A5";
}

public record HistoryEntry(DateTime Time, string Direction, string Device, int Files, long Size, string Status, string Kind = "");   // Kind = what the other device is: "Laptop" (Windows), "Phone" / "Tablet" (Android), "" = unknown

// Display model for the History page
public sealed class HistoryRow
{
    public DateTime Time { get; init; }
    public string Glyph { get; init; } = "";
    public string Title { get; init; } = "";
    public string Sub { get; init; } = "";
    public string Status { get; init; } = "";
    public Brush StatusBrush { get; init; } = null!;
    // Received rows show WHERE the files came from instead of the plain arrow: Android logo for a phone / tablet, Windows logo for a computer
    public Microsoft.UI.Xaml.Visibility ArrowVis { get; init; } = Microsoft.UI.Xaml.Visibility.Visible;
    public Microsoft.UI.Xaml.Visibility AndroidVis { get; init; } = Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility WinVis { get; init; } = Microsoft.UI.Xaml.Visibility.Collapsed;

    public static HistoryRow From(HistoryEntry e)
    {
        var col = e.Status == "Completed" ? Windows.UI.Color.FromArgb(255, 16, 185, 129)
                : e.Status == "Cancelled" || e.Status == "Partial" ? Windows.UI.Color.FromArgb(255, 245, 158, 11)
                : Windows.UI.Color.FromArgb(255, 239, 68, 68);
        bool sent = e.Direction == "Sent";
        var k = (e.Kind ?? "").ToLowerInvariant();
        bool droid = !sent && (k == "phone" || k == "tablet" || k == "android"), win = !sent && (k == "laptop" || k == "windows" || k == "pc");
        return new HistoryRow
        {
            Time = e.Time,
            Glyph = sent ? "\uE898" : "\uE896",
            Title = sent ? $"Sent to {e.Device}" : $"Received from {e.Device}",
            Sub = $"{e.Time:d MMM yyyy, h:mm tt}  •  {e.Files} file{(e.Files == 1 ? "" : "s")}  •  {AppInfo.Fmt(e.Size)}",
            Status = e.Status, StatusBrush = new SolidColorBrush(col),
            ArrowVis = droid || win ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible,
            AndroidVis = droid ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed,
            WinVis = win ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed
        };
    }
}

public static class AppInfo
{
    public static string Version
    {
        get { var v = Assembly.GetExecutingAssembly().GetName().Version; return v == null ? "2.0.0" : $"{v.Major}.{v.Minor}.{v.Build}"; }
    }

    public static string Fmt(double n)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" }; int i = 0;
        while (n >= 1024 && i < 4) { n /= 1024; i++; }
        return $"{n:0.#} {u[i]}";
    }

    public static string Eta(long left, double speed)
    {
        if (speed < 1 || left <= 0) return "—";
        int s = (int)Math.Min(left / speed, 359999);
        if (s < 60) return $"{Math.Max(s, 1)} s";
        if (s < 3600) return $"{s / 60} min {s % 60} s";
        return $"{s / 3600} h {(s % 3600) / 60} min";
    }

    public static string FormatOf(string name)
    {
        var e = Path.GetExtension(name).TrimStart('.');
        return e == "" ? "File" : e.ToUpperInvariant();
    }
}

// Speed from real byte counts, smoothed (exponential moving average) so speed/ETA don't jump around.
public sealed class RateMeter
{
    long lastBytes, lastMs; double ema; bool init;
    public double Speed => ema;
    public void Reset() { init = false; ema = 0; }
    public double Update(long bytes, long nowMs)
    {
        if (!init) { init = true; lastBytes = bytes; lastMs = nowMs; return 0; }
        long dt = nowMs - lastMs; if (dt < 300) return ema;
        double inst = Math.Max(0, bytes - lastBytes) * 1000.0 / dt;
        ema = ema <= 0 ? inst : ema * 0.7 + inst * 0.3;
        lastBytes = bytes; lastMs = nowMs; return ema;
    }
}

public static class HistoryStore
{
    static readonly object gate = new();
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "history.json");

    public static List<HistoryEntry> Load()
    {
        lock (gate)
        {
            try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppJson.Default.ListHistoryEntry) ?? new(); }
            catch { }
            return new();
        }
    }

    static void Save(List<HistoryEntry> l)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(l, AppJson.Default.ListHistoryEntry));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }

    public static void Add(HistoryEntry e)
    {
        lock (gate)
        {
            var l = Load(); l.Insert(0, e);
            if (l.Count > 200) l.RemoveRange(200, l.Count - 200);
            Save(l);
        }
    }

    public static void Clear() { lock (gate) Save(new()); }
}
