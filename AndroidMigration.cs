using System.Diagnostics;
using System.Text.Json;

namespace MoveIt;

// ANDROID -> PC MIGRATION (logic only; the screens are in AndroidUi.cs).
// Honest by design: a browser cannot scan a phone, so everything below works on the JSON scan that the MOVE IT Android Companion App posts
// to /android/scan (see ANDROID_PROTOCOL.md). Without the companion app nothing here is filled and the UI says so.
// NEVER handled here: passwords, tokens, cookies, Wi-Fi passwords, APKs.

public enum AndroidCat { Accounts, CallsContacts, Messages, Apps, Settings, HomeScreen, Images, Videos, Audio, Documents }

public enum Support { Full, Partial, Unsupported }

// What the companion reported for one category.
public enum ScanState { NotScanned, Ready, Empty, PermissionDenied, Unavailable }

public sealed class AndroidItem
{
    public string Id = "", Name = ""; public long Size; public bool Selected = true;
}

public sealed class AndroidCategory
{
    public AndroidCat Id;
    public string Key = "", Title = "", Glyph = "", Why = "";   // Key = wire id ("images"), Why = what MoveIt can and cannot do
    public Support Support;
    public ScanState State = ScanState.NotScanned;
    public int Count; public long Bytes; public string Note = "";
    public bool Selected;
    public List<AndroidItem> Items = new();   // optional, filled when the companion sent a preview list (capped)
    public bool Transferable => Support != Support.Unsupported && State == ScanState.Ready && Count > 0;
    // bytes/count after the user un-ticked single items (only when the item list covers the whole category)
    public long SelBytes => Items.Count > 0 && Items.Count >= Count ? Items.Where(i => i.Selected).Sum(i => i.Size) : Bytes;
    public int SelCount => Items.Count > 0 && Items.Count >= Count ? Items.Count(i => i.Selected) : Count;
}

public enum AppWin { Unchecked, Checking, WingetAvailable, StoreAvailable, NotFound, Unknown }
public enum AppResult { None, Installed, AlreadyInstalled, Skipped, ManualRequired, NoVersion, Failed }

public sealed class AndroidApp
{
    public string Name = "", Package = "", Version = "", Publisher = "";
    public AppWin Win = AppWin.Unchecked; public string WinId = "", WinSource = "";
    public bool AlreadyHere; public bool Selected; public AppResult Result = AppResult.None; public string ResultNote = "";
    public string WinLabel => Win switch
    {
        AppWin.WingetAvailable => "Windows version available",
        AppWin.StoreAvailable => "Microsoft Store version available",
        AppWin.NotFound => "No Windows version found",
        AppWin.Unknown => "Compatibility unknown",
        AppWin.Checking => "Checking…",
        _ => "Not checked yet"
    };
    public bool Installable => (Win == AppWin.WingetAvailable || Win == AppWin.StoreAvailable) && WinId != "";
}

public enum AcctStatus { AvailableForPcSignIn, SignInRequired, ManualSetupRequired, NotSupported }

public sealed class AndroidAccount
{
    public string Provider = "", Id = "", Url = ""; public AcctStatus Status; public bool UserMarkedDone;
    public string StatusLabel => UserMarkedDone ? "Marked as completed by you (MoveIt cannot verify it)" : Status switch
    {
        AcctStatus.AvailableForPcSignIn => "Available for PC sign-in",
        AcctStatus.SignInRequired => "Account detected: sign-in required on Windows",
        AcctStatus.ManualSetupRequired => "Manual setup required",
        _ => "Not supported"
    };
}

public sealed class AndroidScan
{
    public string DeviceName = "", Model = "", AndroidVersion = "";
    public List<AndroidCategory> Cats = Capabilities.NewCategories();
    public List<AndroidApp> Apps = new();
    public List<AndroidAccount> Accounts = new();
    public bool Companion;   // false = browser connection: nothing can be scanned
    public AndroidCategory Cat(AndroidCat c) => Cats.First(x => x.Id == c);
}

public enum Preset { None, Everything, Essential, Custom }

public sealed record PlanSummary(int CategoryCount, int FileCount, long Bytes, TimeSpan Eta, List<string> Excluded, List<string> Warnings);

public static class Capabilities
{
    // What MoveIt can really do per category on a stock, non-rooted phone. Text is shown to the user as-is.
    public static List<AndroidCategory> NewCategories() => new()
    {
        new() { Id = AndroidCat.Accounts, Key = "accounts", Title = "Accounts", Glyph = "\uE77B", Support = Support.Partial,
            Why = "Only the provider and a masked address can be detected. No password, token or cookie is ever read or moved. Move It opens the official sign-in so you log in yourself." },
        new() { Id = AndroidCat.CallsContacts, Key = "contacts", Title = "Calls and contacts", Glyph = "\uE717", Support = Support.Partial,
            Why = "Contacts are exported as a .vcf file (needs the Contacts permission). Call history needs the restricted call-log permission: not available in a Play Store build, so it is only offered when the companion reports it." },
        new() { Id = AndroidCat.Messages, Key = "messages", Title = "Messages", Glyph = "\uE715", Support = Support.Partial,
            Why = "Android only lets the default SMS app read messages. Move It does not bypass that. It is offered only if the companion build is allowed to read SMS. MMS is not supported." },
        new() { Id = AndroidCat.Apps, Key = "apps", Title = "Apps", Glyph = "\uE71D", Support = Support.Partial,
            Why = "Only the list of installed apps is used, to look for Windows versions. Android apps (APK) and their data are never copied to Windows." },
        new() { Id = AndroidCat.Settings, Key = "settings", Title = "Settings", Glyph = "\uE713", Support = Support.Partial,
            Why = "Only a small readable summary (language, accessibility switches). Android settings cannot be applied to Windows. Wi-Fi passwords are never read." },
        new() { Id = AndroidCat.HomeScreen, Key = "homescreen", Title = "Home screen", Glyph = "\uE80F", Support = Support.Partial,
            Why = "Only the wallpaper image, if Android lets the companion read it. The launcher layout cannot be rebuilt on Windows." },
        new() { Id = AndroidCat.Images, Key = "images", Title = "Images", Glyph = "\uE91B", Support = Support.Full, Why = "Photos and pictures from the shared media library (Media permission)." },
        new() { Id = AndroidCat.Videos, Key = "videos", Title = "Videos", Glyph = "\uE714", Support = Support.Full, Why = "Videos from the shared media library (Media permission)." },
        new() { Id = AndroidCat.Audio, Key = "audio", Title = "Audio", Glyph = "\uE8D6", Support = Support.Full, Why = "Music and recordings from the shared media library (Media permission)." },
        new() { Id = AndroidCat.Documents, Key = "documents", Title = "Documents and files", Glyph = "\uE8A5", Support = Support.Full, Why = "Only folders and files YOU pick in Android's file picker (Storage Access Framework). Protected app folders are never touched." }
    };

    // Categories whose bytes are sent as files (the others are lists or setup guidance only).
    public static bool SendsFiles(AndroidCat c) => c != AndroidCat.Accounts && c != AndroidCat.Apps;
}

public static class AndroidPlanner
{
    public static double SpeedBytesPerSec = 6 * 1024 * 1024;   // conservative WiFi default; replaced by the measured speed of the last Android transfer

    public static void Apply(AndroidScan s, Preset p, bool resetItems = true)
    {
        foreach (var c in s.Cats)
        {
            c.Selected = p switch
            {
                Preset.Everything => c.Transferable || (c.Id == AndroidCat.Accounts && s.Accounts.Count > 0) || (c.Id == AndroidCat.Apps && s.Apps.Count > 0),
                Preset.Essential => (c.Id == AndroidCat.Accounts && s.Accounts.Count > 0) || ((c.Id == AndroidCat.CallsContacts || c.Id == AndroidCat.Messages) && c.Transferable),
                _ => c.Selected
            };
            if (resetItems && (p == Preset.Everything || p == Preset.Essential)) foreach (var i in c.Items) i.Selected = true;
        }
    }

    public static PlanSummary Summarize(AndroidScan s)
    {
        long bytes = 0; int files = 0, cats = 0; var excl = new List<string>(); var warn = new List<string>();
        foreach (var c in s.Cats)
        {
            if (c.Selected) cats++;
            if (c.Selected && Capabilities.SendsFiles(c.Id) && c.Transferable) { bytes += c.SelBytes; files += c.SelCount; }
            if (c.Selected && Capabilities.SendsFiles(c.Id) && !c.Transferable) warn.Add($"{c.Title}: selected but nothing can be sent ({Why(c)}).");
            if (!c.Selected) continue;
            if (c.Id == AndroidCat.Accounts) warn.Add("Accounts: only setup guidance. You sign in yourself on Windows; nothing is transferred.");
            if (c.Id == AndroidCat.Apps) warn.Add("Apps: only a check for Windows versions. Android apps are not copied.");
        }
        foreach (var c in s.Cats.Where(c => !c.Transferable && c.Id != AndroidCat.Accounts && c.Id != AndroidCat.Apps))
            excl.Add($"{c.Title}: {Why(c)}");
        if (!s.Companion) warn.Add("Browser connection: only files you pick on the phone can be sent. Scanning needs the Move It Android Companion App.");
        var eta = bytes <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(bytes / Math.Max(SpeedBytesPerSec, 1));
        return new(cats, files, bytes, eta, excl, warn);
    }

    public static string Why(AndroidCategory c) => c.Support == Support.Unsupported ? "not supported" : c.State switch
    {
        ScanState.NotScanned => "not scanned yet",
        ScanState.Empty => "nothing found",
        ScanState.PermissionDenied => "permission not granted on the phone",
        ScanState.Unavailable => string.IsNullOrEmpty(c.Note) ? "not available on this phone or build" : c.Note,
        _ => c.Count == 0 ? "nothing found" : "ready"
    };

    public static string Eta(TimeSpan t) => t.TotalSeconds < 1 ? "–" : t.TotalMinutes < 1 ? $"{Math.Ceiling(t.TotalSeconds)} s" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalHours} h {t.Minutes} min";

    // JSON for GET /android/plan: tells the companion exactly what to upload. Nothing outside this list may be sent.
    public static string PlanJson(AndroidScan s, bool go)
    {
        var cats = s.Cats.Where(c => c.Selected && Capabilities.SendsFiles(c.Id) && c.Transferable).Select(c => new
        {
            id = c.Key,
            excluded = c.Items.Count > 0 && c.Items.Count >= c.Count ? c.Items.Where(i => !i.Selected).Select(i => i.Id).ToArray() : Array.Empty<string>()
        }).ToArray();
        var sum = Summarize(s);
        return JsonSerializer.Serialize(new { ready = go, v = 1, categories = cats, totalBytes = sum.Bytes, totalFiles = sum.FileCount });
    }

    // ---- parse the companion's scan JSON. Every field is optional; unknown fields are ignored; bad data never throws. ----
    public static AndroidScan? ParseScan(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json); var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            var s = new AndroidScan { Companion = true };
            if (r.TryGetProperty("device", out var d) && d.ValueKind == JsonValueKind.Object)
            { s.DeviceName = Str(d, "name"); s.Model = Str(d, "model"); s.AndroidVersion = Str(d, "android"); }
            if (r.TryGetProperty("categories", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var e in cs.EnumerateArray())
                {
                    var c = s.Cats.FirstOrDefault(x => x.Key == Str(e, "id")); if (c == null) continue;
                    c.Count = (int)Math.Clamp(Lng(e, "count"), 0, int.MaxValue); c.Bytes = Math.Max(0, Lng(e, "bytes")); c.Note = Trunc(Str(e, "note"), 200);
                    c.State = Str(e, "state") switch { "ok" => c.Count > 0 ? ScanState.Ready : ScanState.Empty, "empty" => ScanState.Empty, "denied" => ScanState.PermissionDenied, _ => ScanState.Unavailable };
                    if (e.TryGetProperty("items", out var its) && its.ValueKind == JsonValueKind.Array)
                        foreach (var it in its.EnumerateArray().Take(300))
                            c.Items.Add(new AndroidItem { Id = Str(it, "i"), Name = Trunc(Str(it, "n"), 120), Size = Math.Max(0, Lng(it, "s")) });
                }
            if (r.TryGetProperty("apps", out var ap) && ap.ValueKind == JsonValueKind.Array)
                foreach (var e in ap.EnumerateArray().Take(1000))
                {
                    var n = Trunc(Str(e, "name"), 120); if (n == "") continue;
                    s.Apps.Add(new AndroidApp { Name = n, Package = Trunc(Str(e, "package"), 200), Version = Trunc(Str(e, "version"), 40), Publisher = Trunc(Str(e, "publisher"), 120) });
                }
            if (r.TryGetProperty("accounts", out var ac) && ac.ValueKind == JsonValueKind.Array)
                foreach (var e in ac.EnumerateArray().Take(50))
                    s.Accounts.Add(AccountSetup.Describe(Str(e, "provider"), Trunc(Str(e, "id"), 120)));
            if (s.DeviceName == "") s.DeviceName = s.Model != "" ? s.Model : "Android device";
            return s;
        }
        catch { return null; }
    }

    // What the person already chose ON THE PHONE (wire ids such as \"images\", \"contacts\"). null = an older companion that sent no choice.
    public static HashSet<string>? ParseChosen(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json); var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("chosen", out var ch) || ch.ValueKind != JsonValueKind.Array) return null;
            var set = new HashSet<string>();
            foreach (var x in ch.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) set.Add(x.GetString() ?? "");
            return set;
        }
        catch { return null; }
    }

    static string Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static long Lng(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n];
}

// Account guidance. Only an official page / Windows settings page is opened. MoveIt never sees credentials.
public static class AccountSetup
{
    public static AndroidAccount Describe(string provider, string id)
    {
        var p = provider.Trim().ToLowerInvariant();
        if (p.Contains("google")) return new() { Provider = "Google", Id = id, Status = AcctStatus.SignInRequired, Url = "https://accounts.google.com/" };
        if (p.Contains("microsoft") || p.Contains("outlook") || p.Contains("live")) return new() { Provider = "Microsoft", Id = id, Status = AcctStatus.AvailableForPcSignIn, Url = "ms-settings:emailandaccounts" };
        if (p.Contains("samsung")) return new() { Provider = "Samsung", Id = id, Status = AcctStatus.ManualSetupRequired, Url = "https://account.samsung.com/" };
        return new() { Provider = provider == "" ? "Other account" : provider, Id = id, Status = AcctStatus.ManualSetupRequired, Url = "" };
    }

    public static async Task OpenAsync(AndroidAccount a)
    {
        if (a.Url == "") return;
        await Windows.System.Launcher.LaunchUriAsync(new Uri(a.Url));   // official page or ms-settings: only
    }
}

// Windows counterpart lookup. Uses winget's official sources only (winget, msstore). Nothing is hardcoded and nothing is guessed:
// - exact name found => available; both sources answered "none" => No Windows version found (exact-name check only!); winget silent => Unknown.
public static class AppMatcher
{
    public static async Task CheckAsync(IList<AndroidApp> apps, IProgress<(int Done, int Total, string Name)>? progress, CancellationToken ct)
    {
        int n = 0;
        foreach (var a in apps)
        {
            ct.ThrowIfCancellationRequested();
            a.Win = AppWin.Checking; progress?.Report((n, apps.Count, a.Name));
            var name = a.Name;
            var w = await Task.Run(() => Search(name, "winget", ct), ct);
            if (w.answered && w.id != "") { a.Win = AppWin.WingetAvailable; a.WinId = w.id; a.WinSource = "winget"; }
            else
            {
                var m = await Task.Run(() => Search(name, "msstore", ct), ct);
                if (m.answered && m.id != "") { a.Win = AppWin.StoreAvailable; a.WinId = m.id; a.WinSource = "msstore"; }
                else a.Win = w.answered && m.answered ? AppWin.NotFound : AppWin.Unknown;
            }
            if (a.Installable) { var id = a.WinId; var src = a.WinSource; a.AlreadyHere = await Task.Run(() => IsInstalled(id, src, ct), ct) == true; }
            n++;
        }
        progress?.Report((n, apps.Count, ""));
    }

    static (bool answered, string id) Search(string name, string source, CancellationToken ct)
    {
        var o = Run(new[] { "search", "--name", name, "--exact", "--source", source }, 20000, ct, out var code);
        if (o == null) return (false, "");
        if (o.Contains("No package found", StringComparison.OrdinalIgnoreCase) || code == unchecked((int)0x8A150014)) return (true, "");
        if (code != 0) return (false, "");
        // table: header, "-----" separator, then rows "Name  Id  Version  Source" (columns separated by 2+ spaces)
        bool body = false;
        foreach (var line in o.Split('\n'))
        {
            var t = line.TrimEnd('\r');
            if (t.StartsWith("---")) { body = true; continue; }
            if (!body || t.Trim() == "") continue;
            var cols = System.Text.RegularExpressions.Regex.Split(t.Trim(), @"\s{2,}");
            if (cols.Length >= 2 && string.Equals(cols[0].Trim(), name, StringComparison.OrdinalIgnoreCase)) return (true, cols[1].Trim());
        }
        return (true, "");
    }

    static bool? IsInstalled(string id, string source, CancellationToken ct)
    {
        var o = Run(new[] { "list", "--id", id, "--exact", "--source", source }, 20000, ct, out var code);
        if (o == null) return null;
        return code == 0 && !o.Contains("No installed package", StringComparison.OrdinalIgnoreCase);
    }

    static string? Run(string[] args, int ms, CancellationToken ct, out int exit)
    {
        exit = -1;
        try
        {
            var psi = new ProcessStartInfo("winget") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--disable-interactivity");
            using var p = Process.Start(psi); if (p == null) return null;
            p.StandardInput.Close();
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(ms) || ct.IsCancellationRequested) { try { p.Kill(true); } catch { } return null; }
            var o = read.GetAwaiter().GetResult(); exit = p.ExitCode; return o;
        }
        catch { return null; }
    }

    // Installs ONE app after the user agreed in the dialog. winget runs in its own window; package/source agreements are NOT auto-accepted.
    // Exit codes: 0 = installed. 0x8A150061 (package already installed) is treated as AlreadyInstalled; this code is from memory and still has to be verified on a real PC.
    public static async Task InstallAsync(AndroidApp a, CancellationToken ct)
    {
        if (!a.Installable) { a.Result = AppResult.ManualRequired; a.ResultNote = "No official installer source known."; return; }
        try
        {
            var psi = new ProcessStartInfo("winget") { UseShellExecute = false };
            foreach (var x in new[] { "install", "--id", a.WinId, "--exact", "--source", a.WinSource }) psi.ArgumentList.Add(x);
            using var p = Process.Start(psi);
            if (p == null) { a.Result = AppResult.Failed; a.ResultNote = "winget could not be started."; return; }
            await p.WaitForExitAsync(ct);
            a.Result = p.ExitCode == 0 ? AppResult.Installed : p.ExitCode == unchecked((int)0x8A150061) ? AppResult.AlreadyInstalled : AppResult.Failed;
            a.ResultNote = a.Result == AppResult.Failed ? $"winget exit code 0x{p.ExitCode:X8}. It may need administrator approval, or you closed the window." : "";
        }
        catch (OperationCanceledException) { a.Result = AppResult.Skipped; a.ResultNote = "Cancelled."; }
        catch (Exception e) { a.Result = AppResult.Failed; a.ResultNote = e.Message; }
    }
}
