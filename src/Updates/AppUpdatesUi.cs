using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Win32;

namespace MoveIt;

// "Auto updater for apps": winget's official source only. A scan animation runs while winget looks for outdated apps,
// then every app that has an update is listed with its icon, the old and the new version and an Update button.
// Nothing is installed without a button press; agreements are never auto-accepted.
public sealed partial class MainWindow
{
    sealed record AppUpd(string Name, string Id, string Version, string Available)
    {
        public VersionOrder Order => AppVersion.Compare(Version, Available);   // only Newer is a clear update; the rest is shown as "unclear"
    }
    static string VerText(AppUpd a) => VerText(a) + (a.Order == VersionOrder.Newer ? "" : "  (version check unclear)");

    // ---------- parsing 'winget upgrade' ----------
    static List<AppUpd> ParseWinget(string output) => AppUpdateScan.Parse(output).Rows.Select(r => new AppUpd(r.Name, r.Id, r.Version, r.Available)).ToList();

    // the app's real icon when Windows knows it, otherwise a coloured tile with its first letter
    UIElement AppIcon(AppUpd a)
    {
        var colors = new[] { "#2563EB", "#7C3AED", "#DB2777", "#EA580C", "#059669", "#0891B2", "#CA8A04" };
        var hex = colors[(a.Name.Length == 0 ? 0 : (int)(a.Name.Select(ch => (int)ch).Sum() % colors.Length))];
        var c = Windows.UI.Color.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
        var letter = new TextBlock { Text = a.Name.Length > 0 ? a.Name.Substring(0, 1).ToUpperInvariant() : "?", Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var img = new Image { Width = 32, Height = 32, Stretch = Stretch.Uniform, Opacity = 0 };
        var tile = new Grid { Width = 44, Height = 44 };
        var back = new Border { CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(c) };
        tile.Children.Add(back); tile.Children.Add(letter); tile.Children.Add(img);
        // the list is already on screen; the logo (disk cache, installed app, winget manifest, publisher site) arrives later and fades in
        async void Load()
        {
            try
            {
                var res = await AppIconStore.GetAsync(a.Name, a.Id, a.Available.Length > 0 ? a.Available : a.Version);
                if (res == null) return;                       // nothing found: the letter tile stays
                var bi = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 96 };   // 96 px for a 32 px logo: sharp on 2x screens
                bi.ImageOpened += (_, _) =>
                {
                    letter.Visibility = Visibility.Collapsed;
                    // neutral tile: dark behind light logos, light behind dark or colourful ones, so every logo stays visible
                    back.Background = new SolidColorBrush(res.LogoIsLight ? Windows.UI.Color.FromArgb(255, 42, 45, 52) : Windows.UI.Color.FromArgb(255, 243, 244, 246));
                    bool animate; try { animate = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; } catch { animate = true; }
                    if (!animate) { img.Opacity = 1; return; }  // reduced motion: no fade
                    var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(220) };
                    var sb = new Storyboard(); Storyboard.SetTarget(fade, img); Storyboard.SetTargetProperty(fade, "Opacity"); sb.Children.Add(fade);
                    sb.Completed += (_, _) => img.Opacity = 1;
                    sb.Begin();
                };
                bi.ImageFailed += (_, _) => { img.Source = null; img.Opacity = 0; try { File.Delete(res.Path); } catch { } };   // never a broken-image box: the letter tile stays
                bi.UriSource = new Uri(res.Path);
                img.Source = bi;
            }
            catch { }
        }
        Load();
        return tile;
    }

    // spinning ring + two pulses while winget scans
    static UIElement UpdateScanAnim()
    {
        var accent = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 56, 189, 248));
        var sb = new Storyboard();
        var g = new Grid { Width = 140, Height = 140, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 2; i++)
        {
            var sc = new ScaleTransform { CenterX = 45, CenterY = 45 };
            var ring = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 90, Height = 90, Stroke = accent, StrokeThickness = 2, RenderTransform = sc, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(ring);
            Anim(sb, sc, "ScaleX", 0.5, 1.5, 1.8, i * 0.9); Anim(sb, sc, "ScaleY", 0.5, 1.5, 1.8, i * 0.9); Anim(sb, ring, "Opacity", 0.9, 0, 1.8, i * 0.9);
        }
        var rot = new RotateTransform { CenterX = 28, CenterY = 28 };
        g.Children.Add(new FontIcon { Glyph = "\uE895", FontSize = 56, Foreground = accent, RenderTransform = rot, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        Anim(sb, rot, "Angle", 0, 360, 2.2, 0);
        g.Loaded += (_, _) => sb.Begin(); g.Unloaded += (_, _) => sb.Stop();
        return g;
    }

    static async Task<string> RunWinget(CancellationToken ct, params string[] args)
    {
        if (!StoreEdition.MayRunWinget) throw new InvalidOperationException("Windows Package Manager is used only after you agree. Open \"Auto updater for apps\" and press Continue.");
        var psi = new ProcessStartInfo(WingetExe()) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var read = p.StandardOutput.ReadToEndAsync();
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromSeconds(120));
        try { await p.WaitForExitAsync(to.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; throw new TimeoutException("winget did not answer. Run 'winget upgrade' once in a terminal, then try again."); }
        return await read;
    }

    // ---------- running one update in the background (no console window) ----------
    // winget runs hidden (CreateNoWindow, no shell), its output is read live and turned into "Downloading 45%" / "Installing..." for the row.
    // winget prints progress bars with backspaces and carriage returns, so the text is cut at \r and \n, \b erases one character and control codes are removed.
    static bool wingetTermsOk;   // the user said "Continue" once in this session; never stored

    async Task<bool> EnsureWingetTerms()
    {
        if (StoreEdition.IsStore && !await WingetConsent()) return false;   // Store edition: winget is asked about only after this agreement
        if (wingetTermsOk) return true;
        if (!await AskOnToolPage("Install apps and updates with winget?", "winget will download and install apps and updates from its official source. By continuing you accept the package licence terms shown by each publisher. Windows may ask for permission during an install. Continue?", "Continue", "Cancel")) return false;
        wingetTermsOk = true; return true;
    }

    // The updater log is ALWAYS on: %LOCALAPPDATA%\MoveIt\update-log.txt (a small file, the oldest lines are dropped when it grows past about 200 KB)
    static readonly object logGate = new();
    // the last lines of the current update are always kept in memory, so "Details" works without the log switch
    static readonly List<string> recentLog = new();
    static string RecentDetails() { lock (logGate) return string.Join(Environment.NewLine, recentLog); }
    static string DetailsFor(AppUpd a, string msg) =>
        $"App: {a.Name} ({a.Id}){Environment.NewLine}Version: {a.Version} > {a.Available}{Environment.NewLine}Result: {msg}{Environment.NewLine}{Environment.NewLine}{RecentDetails()}";
    // a copy of the app that is running right now (same name as the app in the list); never Move It itself
    static List<Process> RunningCopies(string appName)
    {
        var res = new List<Process>();
        try
        {
            string want = Regex.Replace(appName, "[^A-Za-z0-9]", "").ToLowerInvariant();
            if (want.Length < 4 || want.StartsWith("moveit")) return res;
            int me = Environment.ProcessId;
            foreach (var pr in Process.GetProcesses())
            {
                bool keep = false;
                try { keep = pr.Id != me && Regex.Replace(pr.ProcessName, "[^A-Za-z0-9]", "").ToLowerInvariant() == want; } catch { }
                if (keep) res.Add(pr); else { try { pr.Dispose(); } catch { } }
            }
        }
        catch { }
        return res;
    }
    static void UpdLog(string text)
    {
        try { lock (logGate) { recentLog.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + text); if (recentLog.Count > 80) recentLog.RemoveAt(0); } } catch { }
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt"); Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "update-log.txt");
            lock (logGate)
            {
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > 200 * 1024)   // keep only the newest part, so the file stays small
                    {
                        var keep = File.ReadAllLines(file).TakeLast(600).ToArray();
                        File.WriteAllLines(file, keep);
                    }
                }
                catch { }
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine);
            }
        }
        catch { }
    }

    static readonly Regex AnsiRe = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    static readonly Regex SizeRe = new(@"(\d+(?:[.,]\d+)?)\s*(B|KB|MB|GB)\s*/\s*(\d+(?:[.,]\d+)?)\s*(B|KB|MB|GB)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex PctRe = new(@"(?<!\d)(\d{1,3})\s*%", RegexOptions.Compiled);

    static double ToBytes(string n, string unit)
    {
        double v = double.Parse(n.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
        return unit.ToUpperInvariant() switch { "KB" => v * 1024, "MB" => v * 1024 * 1024, "GB" => v * 1024 * 1024 * 1024, _ => v };
    }

    // reads a stream and calls onLine for every finished line (a line ends at \r or \n)
    static async Task PumpLines(StreamReader rd, Action<string> onLine)
    {
        var buf = new char[512]; var sb = new StringBuilder();
        void Flush()
        {
            if (sb.Length == 0) return;
            var line = AnsiRe.Replace(sb.ToString(), "");
            sb.Clear();
            line = new string(line.Where(c => c >= ' ' || c == '\t').ToArray());
            if (line.Trim().Length > 0) onLine(line);
        }
        while (true)
        {
            int n = await rd.ReadAsync(buf, 0, buf.Length);   // no ConfigureAwait(false): the code after it runs on the UI thread, so row updates are safe
            if (n <= 0) break;
            for (int i = 0; i < n; i++)
            {
                char c = buf[i];
                if (c == '\r' || c == '\n') Flush();
                else if (c == '\b') { if (sb.Length > 0) sb.Length--; }
                else sb.Append(c);
            }
        }
        Flush();
    }

    static readonly HttpClient sizeHttp = new() { Timeout = TimeSpan.FromSeconds(12) };

    // The size of the installer, so the row can show a real percent. winget itself prints no progress bar when its output is redirected.
    // "winget show" gives the installer address, a HEAD request gives its size. 0 = unknown (the row then shows the downloaded MB only).
    static async Task<long> WingetInstallerSize(string id, CancellationToken ct)
    {
        try
        {
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromSeconds(25));
            var txt = await RunWinget(to.Token, "show", "--id", id, "--exact", "--source", "winget", "--accept-source-agreements", "--disable-interactivity");
            var m = Regex.Match(txt, @"Installer Url:\s*(https://\S+)", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            using var req = new HttpRequestMessage(HttpMethod.Head, m.Groups[1].Value);
            using var resp = await sizeHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, to.Token);
            return resp.Content.Headers.ContentLength ?? 0;
        }
        catch { return 0; }
    }

    // bytes that winget has written to its download folder since startUtc (winget keeps the installer in %TEMP%\WinGet\<id>.<version>\)
    // Only real installer files count: at least 64 KB, not a manifest/log/json, written after the start. Files inside the folder named after the package id win;
    // if winget uses another folder name, any such file counts. (Tiny files used to be counted too, which gave a fake "99% of 0.0 MB".)
    static long WingetDownloadedBytes(DateTime startUtc, string id)
    {
        long mine = 0, any = 0;
        try
        {
            string root = Path.Combine(Path.GetTempPath(), "WinGet");
            if (!Directory.Exists(root)) return 0;
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try
                {
                    if (f.LastWriteTimeUtc < startUtc.AddSeconds(-3) || f.Length < 65536) continue;
                    var ext = f.Extension;
                    if (ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase) || ext.Equals(".log", StringComparison.OrdinalIgnoreCase) || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase) || ext.Equals(".json", StringComparison.OrdinalIgnoreCase)) continue;
                    any += f.Length;
                    if ((f.DirectoryName ?? "").Contains(id, StringComparison.OrdinalIgnoreCase)) mine += f.Length;
                }
                catch { }
            }
        }
        catch { }
        return mine > 0 ? mine : any;
    }

    // for the log only: every file under %TEMP%\WinGet (any size, any type), so a slow or stuck download can be seen in update-log.txt
    static string WingetFolderSnapshot()
    {
        try
        {
            string root = Path.Combine(Path.GetTempPath(), "WinGet");
            if (!Directory.Exists(root)) return "no WinGet folder in %TEMP% yet";
            long total = 0; int count = 0; var newest = new List<string>();
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try { total += f.Length; count++; newest.Add(f.LastWriteTimeUtc.Ticks.ToString("D20") + "|" + f.FullName.Substring(root.Length) + " (" + f.Length + " B)"); } catch { }
            }
            var top = newest.OrderByDescending(x => x).Take(3).Select(x => x.Substring(x.IndexOf('|') + 1));
            return $"{count} file(s), {total} bytes. Newest: " + (count == 0 ? "-" : string.Join("; ", top));
        }
        catch (Exception ex) { return "folder not readable: " + Plain.Why(ex); }
    }

    /// <summary>Runs "winget upgrade" (or "winget install" when install is true) for one package in the background. report(text, fraction): fraction 0..1 while a real percentage is known, otherwise null.
    /// Throws OperationCanceledException when ct is cancelled (the process tree is killed), Win32Exception when winget is not installed.</summary>
    static async Task<(bool Ok, string Message)> RunWingetUpdate(string id, CancellationToken ct, Action<string, double?> report, bool install = false, string? available = null)
    {
        var result = await RunWingetHidden(id, ct, report, install);   // both editions: no setup window per app
        if (!install && available != null && result.Ok && result.Message == "Updated")
        {
            report("Checking the new version...", null);
            result = await VerifyUpdated(id, available, ct);   // "Updated" is only said when the installed version is read back
        }
        AddUpdateHistory(id, result.Message, available);
        return result;
    }

    // winget said "done". Read the installed version back: only a version at least as new as the offered one counts as updated.
    static async Task<(bool Ok, string Message)> VerifyUpdated(string id, string available, CancellationToken ct)
    {
        var r = await Winget.RunAsync(new[] { "list", "--id", id, "--exact", "--accept-source-agreements" }, TimeSpan.FromSeconds(45), ct);
        var now = r.Code == 0 ? AppUpdateScan.ListedVersion(r.Text, id) : null;
        UpdLog($"verify update {id}: installed now = {now ?? "not readable"}, offered = {available}");
        return AppUpdateScan.Verify(now, available) switch
        {
            UpdateCheck.Confirmed => (true, "Updated"),
            UpdateCheck.StillOld => (false, $"winget said it finished, but the app still shows version {now}. Close the app, then press Try again, or restart Windows."),
            _ => (true, "Finished, but Move It could not confirm the new version. Open the app to check.")
        };
    }

    static string UpdateHistoryFile => Path.Combine(ReportStore.Folder, "app-update-history.txt");

    static void AddUpdateHistory(string id, string result, string? available = null)
    {
        try
        {
            Directory.CreateDirectory(ReportStore.Folder);
            lock (logGate)
            {
                File.AppendAllText(UpdateHistoryFile, $"{DateTime.Now:yyyy-MM-dd HH:mm}  |  {id}  |  {(available != null ? "to " + available + "  |  " : "")}{result}{Environment.NewLine}");
                var all = File.ReadAllLines(UpdateHistoryFile);
                if (all.Length > 1500) File.WriteAllLines(UpdateHistoryFile, AppUpdateScan.TrimHistory(all, 1000));   // the file never grows without end
            }
        }
        catch { }
    }

    // under the list: what happened before, and (Store edition) Microsoft Store's own update page for Store apps
    UIElement UpdateLinks()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        var history = new HyperlinkButton { Content = "Update history", Padding = new Thickness(0) };
        history.Click += async (_, _) =>
        {
            if (!File.Exists(UpdateHistoryFile)) { await Msg("Update history", "No update has been run from Move It yet."); return; }
            try { Process.Start(new ProcessStartInfo(UpdateHistoryFile) { UseShellExecute = true }); } catch (Exception ex) { await Msg("Update history", Plain.Why(ex)); }
        };
        row.Children.Add(history);
        row.Children.Add(new HyperlinkButton { Content = "Microsoft Store app updates", NavigateUri = new Uri("ms-windows-store://downloadsandupdates"), Padding = new Thickness(0) });   // Store apps are not in winget's list: the Store updates them
        return row;
    }

    static async Task<(bool Ok, string Message)> RunWingetHidden(string id, CancellationToken ct, Action<string, double?> report, bool install)
    {
        if (!StoreEdition.MayRunWinget) return (false, "Windows Package Manager was not allowed yet.");
        // --accept-package-agreements is only passed after the user pressed "Continue" in EnsureWingetTerms
        string wlog = Path.Combine(Path.GetTempPath(), "moveit-winget-" + Guid.NewGuid().ToString("N") + ".log");   // winget's own log: its tail goes to update-log.txt when something goes wrong
        var psi = Winget.HiddenStart(WingetExe(), new[] { install ? "install" : "upgrade", "--id", id, "--exact", "--source", "winget", "--silent", "--disable-interactivity", "--accept-source-agreements", "--accept-package-agreements", "--log", wlog });
        lock (logGate) recentLog.Clear();
        UpdLog("==== update start ====");
        UpdLog("command: winget " + string.Join(" ", psi.ArgumentList));
        UpdLog("output redirected: stdout=yes, stderr=yes, stdin=yes (closed), window=hidden. winget prints no progress bar in this mode.");
        UpdLog("running as administrator: " + DriverEngine.IsAdmin());
        UpdLog("download folder at start: " + WingetFolderSnapshot());
        var startUtc = DateTime.UtcNow;
        // the size is only for the % text. It starts after 8 s: a second winget started at the same moment fights the update for winget's source database and made the start slow
        var sizeTask = Task.Run(async () => { await Task.Delay(8000, ct); return await WingetInstallerSize(id, ct); }, ct);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });   // true = the installer winget started is stopped too

        // phase / frac / lastText are only touched on the UI thread (every await below continues there), so no locks are needed
        var seen = new List<string>(); string phase = "start", lastText = "", lastSeen = ""; double? frac = null; long total = 0;
        void Say(string text, double? f)
        {
            if (text == lastText && f == frac) return;   // do not touch the UI for the same text again
            lastText = text; report(text, f);
        }
        void Line(string raw)
        {
            var l = raw.Trim(); if (l.Length < 2) return;   // a lone spinner character
            UpdLog("  | " + l);
            seen.Add(l); if (seen.Count > 60) seen.RemoveAt(0);
            if (l.Length > 6 && !l.StartsWith("-") && !l.StartsWith("\\")) lastSeen = l.Length > 140 ? l[..140] : l;
            bool Has(string t) => l.Contains(t, StringComparison.OrdinalIgnoreCase);
            if (Has("Starting package install") || l.StartsWith("Installing", StringComparison.OrdinalIgnoreCase)) { phase = "install"; frac = null; }
            else if (Has("Successfully verified installer hash")) { phase = "verify"; frac = null; }
            else if (Has("Downloading") && phase == "start") { phase = "dl"; }   // percent stays unknown until a real size or percent arrives (it used to be set to 0 here and then never moved)
            var m = SizeRe.Match(l);
            if (m.Success && phase != "install")
            {
                double cur = ToBytes(m.Groups[1].Value, m.Groups[2].Value), tot = ToBytes(m.Groups[3].Value, m.Groups[4].Value);
                if (tot > 0) { phase = "dl"; total = (long)tot; frac = Math.Min(1, cur / tot); }
            }
            else
            {
                var pm = PctRe.Match(l);
                if (pm.Success && phase == "dl" && int.TryParse(pm.Groups[1].Value, out var pc) && pc <= 100 && pc > 0) frac = pc / 100.0;
            }
            string text = phase switch
            {
                "dl" => frac is double f ? $"Downloading {(int)Math.Round(f * 100)}%" : "Downloading...",
                "verify" => "Checking the download...",
                "install" => "Installing... Windows may ask for permission",
                _ => "Starting..."
            };
            Say(text, phase == "dl" ? frac : null);
        }

        // winget prints nothing while it downloads when its output is redirected. Its download folder still grows, so this loop counts the bytes
        // (every 700 ms) and the row says "Downloading 42%  (12.4 of 29.5 MB)", or "Downloading 12.4 MB" when the size is unknown.
        // It also says so when winget has been silent for a long time, instead of sitting on "Starting..." for minutes.
        using var beat = new CancellationTokenSource();
        async Task Heartbeat()
        {
            double quiet = 0; int tick = 0;
            while (!beat.IsCancellationRequested)
            {
                try { await Task.Delay(700, beat.Token); } catch (OperationCanceledException) { return; }
                if (++tick % 7 == 0)   // about every 5 seconds: what is really on disk, for update-log.txt
                {
                    var snap = await Task.Run(WingetFolderSnapshot);
                    UpdLog($"[{(int)(DateTime.UtcNow - startUtc).TotalSeconds}s] phase={phase} counted={WingetDownloadedBytes(startUtc, id)} B | folder: {snap}");
                }
                if (phase == "install" || phase == "verify") continue;
                if (total == 0 && sizeTask.IsCompletedSuccessfully) { total = sizeTask.Result; if (total < 1048576) total = 0; }   // a size under 1 MB is an error page, not the installer
                long bytes = await Task.Run(() => WingetDownloadedBytes(startUtc, id));
                if (beat.IsCancellationRequested) return;
                if (bytes > 0)
                {
                    quiet = 0; phase = "dl";
                    double mb = bytes / 1048576.0;
                    if (total > 0)
                    {
                        double f = Math.Min(0.99, (double)bytes / total);
                        if (frac == null || f > frac) frac = f;   // never go backwards
                        Say($"Downloading {(int)Math.Round(frac.Value * 100)}%  ({mb:0.0} of {total / 1048576.0:0.0} MB)", frac);
                    }
                    else Say($"Downloading {mb:0.0} MB", null);
                }
                else
                {
                    quiet += 0.7;
                    if (phase == "start" && quiet > 40) Say("Still waiting for winget... If a Windows permission window opened, choose Yes.", null);
                    else if (phase == "dl" && quiet > 25)
                    {
                        int secs = (int)quiet / 5 * 5;
                        Say(quiet > 60 && lastSeen.Length > 0 ? $"winget is not downloading ({secs} s). Its last message: {lastSeen}" : $"winget says it is downloading, but nothing arrives yet ({secs} s)...", null);
                    }
                }
            }
        }
        var beatTask = Heartbeat();
        try { await Task.WhenAll(PumpLines(p.StandardOutput, Line), PumpLines(p.StandardError, Line)); }
        finally { beat.Cancel(); }
        try { await beatTask; } catch { }
        await p.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        UpdLog("exit code " + p.ExitCode + " (0x" + unchecked((uint)p.ExitCode).ToString("X8") + ")");
        try
        {
            UpdLog("download folder at end: " + WingetFolderSnapshot());
            if (File.Exists(wlog)) { UpdLog("winget verbose log tail (last 40 lines):"); foreach (var tl in File.ReadLines(wlog).TakeLast(40)) UpdLog("  > " + tl); }
            else UpdLog("winget wrote no log file at " + wlog);
            File.Delete(wlog);
        }
        catch { }
        return WingetOutcome(p.ExitCode, seen);
    }

    // winget's exit codes (its published return-code list, as HRESULT numbers) and its last lines -> one short sentence in plain English
    static (bool Ok, string Message) WingetOutcome(int code, List<string> seen)
    {
        if (code == 0) return (true, "Updated");
        uint u = unchecked((uint)code);
        var text = string.Join("\n", seen);
        bool Has(string t) => text.Contains(t, StringComparison.OrdinalIgnoreCase);
        if (Has("exit code: 1223") || Has("exit code: 1602") || Has("cancelled by the user") || Has("canceled by the user") || u == 0x8A15010Cu)
            return (false, "Windows permission was cancelled. Press Try again and choose Yes.");
        switch (u)
        {
            case 0x8A15002Bu: case 0x8A15010Du: return (true, "Already up to date");
            case 0x8A150061u: return (true, "Already installed");
            case 0x8A150109u: case 0x8A15010Au: case 0x8A15010Bu: return (true, "Updated. Restart Windows to finish.");
            case 0x8A150101u: case 0x8A150103u: case 0x8A150111u: return (false, "The app is running. Close it, then press Try again.");
            case 0x8A150107u: return (false, "No internet connection. Check your network, then press Try again.");
            case 0x8A150011u: return (false, "The download did not match its safety check, so it was not installed. Try again later.");
            case 0x8A150105u: return (false, "Not enough free disk space for this update.");
            case 0x8A15010Fu: return (false, "A rule on this PC blocks this install.");
            case 0x8A150010u: return (false, "winget has no installer for this app on this PC.");
        }
        if (Has("exit code: 1618")) return (false, "Another install is running. Wait a minute, then press Try again.");
        if (Has("hash does not match") || Has("hash mismatch")) return (false, "The download did not match its safety check, so it was not installed. Try again later.");
        if (Has("administrator")) return (false, "This update needs permission. Press Try again and choose Yes when Windows asks.");
        if (Has("internet connection") || Has("could not be resolved") || Has("no network")) return (false, "No internet connection. Check your network, then press Try again.");
        if (Has("is running") || Has("in use")) return (false, "The app is running. Close it, then press Try again.");
        var last = seen.LastOrDefault(l => l.Length > 3 && !l.StartsWith("Found ", StringComparison.OrdinalIgnoreCase)) ?? "";
        if (last.Length > 110) last = last.Substring(0, 110) + "...";
        return (false, $"winget could not finish (code 0x{u:X8}). {last}".Trim());
    }

    async void AppUpdates_Click(object s, RoutedEventArgs e)
    {
        if (await AdminReady(StoreFeature.AppUpdater) && await WingetConsent()) AppUpdatesOpen(s, e);
    }

    async void AppUpdatesOpen(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        CancellationTokenSource? work = null, running = null;   // work = the scan, running = the update that is running now
        DispatcherTimer? lines = null, bgPoll = null;
        TextBlock Title(string t) => new() { Text = t, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };

        void ShowMessage(string head, string text)
        {
            var again = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(again, true); again.Click += (_, _) => Scan();
            var p = new StackPanel { Spacing = 14, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(Title(head)); p.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center }); p.Children.Add(again);
            stage.Content = p;
        }

        async void Scan()
        {
            work?.Cancel(); work = new CancellationTokenSource(); var ct = work.Token;
            var status = new TextBlock { Text = "Reading the apps installed on this laptop...", HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MiCaption"] };
            var steps = new[] { "Reading the apps installed on this laptop...", "Asking winget's official source for newer versions...", "Comparing version numbers...", "Almost done..." };
            int n = 0; lines?.Stop(); lines = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            lines.Tick += (_, _) => { n = Math.Min(n + 1, steps.Length - 1); status.Text = steps[n]; };
            var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center }; ToolStyle(cancel);
            cancel.Click += (_, _) => { work?.Cancel(); CloseToolPage(); };
            var p = new StackPanel { Spacing = 16, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(UpdateScanAnim()); p.Children.Add(Title("Scanning for outdated apps")); p.Children.Add(new ProgressBar { IsIndeterminate = true }); p.Children.Add(status); p.Children.Add(cancel);
            stage.Content = p; lines.Start();
            string output;
            try { output = await RunWinget(ct, "upgrade", "--source", "winget", "--accept-source-agreements", "--disable-interactivity"); }
            catch (OperationCanceledException) { return; }
            catch (System.ComponentModel.Win32Exception) { lines.Stop(); ShowMessage("winget was not found", "Install 'App Installer' from the Microsoft Store, then scan again."); return; }
            catch (Exception ex) { lines.Stop(); ShowMessage("The scan could not finish", Plain.Why(ex)); return; }
            lines.Stop();
            if (ct.IsCancellationRequested) return;
            ShowResults(AppUpdateScan.Parse(output), output);
        }

        void ShowResults(AppScanResult scan, string raw)
        {
            var list = scan.Rows.Select(r => new AppUpd(r.Name, r.Id, r.Version, r.Available)).ToList();
            var p = new StackPanel { Spacing = 10, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center };
            if (list.Count == 0)
            {
                bool clean = scan.Reading == ScanReading.NoUpdates;   // unreadable output is never called "no updates"
                p.Children.Add(new FontIcon { Glyph = "\uE930", FontSize = 56, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 61, 220, 132)), HorizontalAlignment = HorizontalAlignment.Center });
                p.Children.Add(Title(clean ? "No updates found" : "The update list could not be read"));
                if (!clean) p.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 220, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new TextBlock { Text = raw.Trim(), FontFamily = new FontFamily("Consolas"), IsTextSelectionEnabled = true } });
                var rescan = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(rescan); rescan.Click += (_, _) => Scan();
                p.Children.Add(rescan);
                p.Children.Add(Caption("Apps that winget cannot check are not counted here. Apps from the Microsoft Store are updated by the Store (link below)."));
                if (scan.UnknownVersionApps > 0) p.Children.Add(Caption($"{scan.UnknownVersionApps} app(s) have a version Windows cannot read, so Move It does not say whether they are outdated."));
                p.Children.Add(UpdateLinks()); stage.Content = p; return;
            }
            var listPanel = new StackPanel { Spacing = 10 };   // only this list scrolls; the title above and the buttons below stay in place
            p.Children.Add(Title($"{list.Count} app update(s) available"));
            p.Children.Add(Caption("Tick the apps you want to update, then press the button. winget installs them from its official source. Windows may ask for permission."));
            int unclear = list.Count(x => x.Order != VersionOrder.Newer);
            if (unclear > 0) p.Children.Add(Caption($"{unclear} app(s) are listed by winget, but their version numbers do not clearly show a newer version. They are not updated automatically in the background."));
            if (scan.Dropped > 0) p.Children.Add(Caption($"{scan.Dropped} line(s) of winget's list could not be read and are not shown."));
            if (scan.UnknownVersionApps > 0) p.Children.Add(Caption($"{scan.UnknownVersionApps} more app(s) have a version Windows cannot read and are not checked."));
            var rowsUi = new List<(CheckBox cb, Button b, AppUpd a, TextBlock st, ProgressBar pb)>();
            var selectAll = new CheckBox { Content = "Select all", IsChecked = true };
            var go = new Button { HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(go, true);
            var overall = new ProgressBar { Minimum = 0, Maximum = list.Count, Value = 0, Visibility = Visibility.Collapsed };
            var overallText = new TextBlock { Style = (Style)Application.Current.Resources["MiCaption"], HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            bool busy = false, syncing = false, stopQueue = false; Button? activeBtn = null;
            var pending = new List<(CheckBox cb, Button b, AppUpd a, TextBlock st, ProgressBar pb)>();    // apps whose Update was pressed while another update was running: they start one after the other
            var batchRows = new List<(CheckBox cb, Button b, AppUpd a, TextBlock st, ProgressBar pb)>();  // rows of a running "Update selected": they are already in line, a second click must not add them again
            void Refresh()
            {
                int n = rowsUi.Count(r => r.cb.IsChecked == true && r.b.IsEnabled);
                go.Content = n == 0 ? "Choose at least one app" : $"Update selected ({n})"; go.IsEnabled = n > 0 && !busy;
            }
            async Task<int> DrainPending()
            {
                int okCount = 0;
                while (pending.Count > 0)
                {
                    if (stopQueue)   // Cancel pressed or winget missing: the waiting apps go back to "Update"
                    {
                        foreach (var q in pending) { q.st.Text = VerText(q.a); q.b.Content = "Update"; q.b.IsEnabled = true; }
                        pending.Clear(); break;
                    }
                    var n = pending[0]; pending.RemoveAt(0);
                    try { if (await UpdateOne(n)) okCount++; } catch (Exception ex) { UpdLog("queue error: " + ex); }
                }
                return okCount;
            }
            async Task<bool> UpdateOne((CheckBox cb, Button b, AppUpd a, TextBlock st, ProgressBar pb) r)
            {
                // everything runs in the background: no console window. The row shows the live state, the button becomes "Cancel".
                r.cb.IsEnabled = false; r.pb.Visibility = Visibility.Visible; r.pb.IsIndeterminate = true; r.pb.Maximum = 1; r.pb.Value = 0;
                if (r.pb.Parent is StackPanel oldPanel) foreach (var oldLink in oldPanel.Children.OfType<FrameworkElement>().Where(x => (x.Tag as string) == "fail-links").ToList()) oldPanel.Children.Remove(oldLink);
                // the app is open right now: an update can fail while it runs. Ask once, close it politely (never forced).
                var openCopies = RunningCopies(r.a.Name);
                if (openCopies.Count > 0)
                {
                    bool closeIt = false;
                    try { closeIt = await AskOnToolPage(r.a.Name + " is open", r.a.Name + " is running now. The update can fail while it is open. Move It can close it for you (save your work first).", "Close it and update", "Update anyway"); } catch { }
                    if (closeIt)
                    {
                        r.st.Text = "Closing " + r.a.Name + "...";
                        foreach (var oc in openCopies) { try { oc.CloseMainWindow(); } catch { } }
                        for (int w = 0; w < 25 && openCopies.Any(oc => { try { return !oc.HasExited; } catch { return false; } }); w++) await Task.Delay(200);
                        if (openCopies.Any(oc => { try { return !oc.HasExited; } catch { return false; } })) UpdLog("app did not close by itself: " + r.a.Name);
                    }
                    foreach (var oc in openCopies) { try { oc.Dispose(); } catch { } }
                }
                r.st.Text = "Starting..."; r.b.Content = "Cancel"; r.b.IsEnabled = true; activeBtn = r.b;
                Toasts.Progress("Updating " + r.a.Name, 0, "", "Starting...");
                var my = new CancellationTokenSource(); running = my;
                bool ok = false, cancelled = false, finished = false, noWinget = false; string msg;
                try
                {
                    var res = await RunWingetUpdate(r.a.Id, my.Token, (text, frac) =>
                    {
                        if (finished || my.IsCancellationRequested) return;   // a late message must not bring the old "Updating..." toast back
                        r.st.Text = text;
                        Toasts.Progress("Updating " + r.a.Name, frac ?? 0, frac is double pf ? (int)Math.Round(pf * 100) + "%" : "", text);
                        if (frac is double f) { r.pb.IsIndeterminate = false; r.pb.Value = Math.Clamp(f, 0, 1); } else r.pb.IsIndeterminate = true;
                    }, available: r.a.Available);
                    ok = res.Ok; msg = res.Message;
                }
                catch (OperationCanceledException) { cancelled = true; stopQueue = true; msg = "Cancelled"; }
                catch (System.ComponentModel.Win32Exception)
                {
                    stopQueue = true; noWinget = true; msg = "winget was not found on this PC. Install 'App Installer' from the Microsoft Store.";
                    if (r.pb.Parent is StackPanel rowPanel && !rowPanel.Children.OfType<HyperlinkButton>().Any())
                        rowPanel.Children.Add(new HyperlinkButton { Content = "Open App Installer in the Microsoft Store", NavigateUri = new Uri("https://apps.microsoft.com/detail/9nblggh4nns1"), Padding = new Thickness(0) });
                    UpdLog("winget not found");
                }
                catch (Exception ex) { msg = "Update could not start: " + Plain.Why(ex); UpdLog("error: " + ex); }
                finished = true; running = null; activeBtn = null; my.Dispose();
                r.st.Text = msg;
                r.pb.IsIndeterminate = false; r.pb.Value = ok ? 1 : 0;
                r.b.Content = ok ? "Done" : cancelled ? "Update" : "Try again"; r.b.IsEnabled = !ok; r.cb.IsEnabled = !ok; if (ok) r.cb.IsChecked = false;
                if (ok) Toasts.Done("App updated", r.a.Name + " is up to date.");
                else { Toasts.Done(cancelled ? "Update cancelled" : "Update stopped", r.a.Name + ": " + msg); if (!cancelled) Toasts.Notify("Update failed", r.a.Name + ": " + msg); }
                if (!ok && !cancelled && !noWinget && r.pb.Parent is StackPanel failPanel)
                {
                    // what went wrong, for the person (or for support): Details shows it, Copy details copies it, the third link runs winget in a normal window
                    string details = DetailsFor(r.a, msg);
                    var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Tag = "fail-links" };
                    var box = new TextBlock { Text = details, Style = (Style)Application.Current.Resources["MiCaption"], Opacity = 0.75, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed, Tag = "fail-links" };
                    var dBtn = new HyperlinkButton { Content = "Details", Padding = new Thickness(0) };
                    dBtn.Click += (_, _) => { box.Visibility = box.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; };
                    var cBtn = new HyperlinkButton { Content = "Copy details", Padding = new Thickness(0) };
                    cBtn.Click += (_, _) => { try { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(details); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); cBtn.Content = "Copied"; } catch { } };
                    links.Children.Add(dBtn); links.Children.Add(cBtn);
                    if (!StoreEdition.IsStore && Regex.IsMatch(r.a.Id, @"^[A-Za-z0-9._+-]+$"))   // Store edition: no cmd window from here
                    {
                        var wBtn = new HyperlinkButton { Content = "Open winget in a window", Padding = new Thickness(0) };
                        wBtn.Click += (_, _) => { if (!StoreEdition.MayRunWinget || !Winget.ValidId(r.a.Id)) return; try { Process.Start(new ProcessStartInfo("cmd.exe", "/k winget upgrade --id " + r.a.Id + " --exact --source winget") { UseShellExecute = true }); } catch { } };
                        links.Children.Add(wBtn);
                    }
                    failPanel.Children.Add(links); failPanel.Children.Add(box);
                }
                return ok;
            }
            // ---- Keep updating in the background (BackgroundUpdates.cs): the page can be closed, the notification shows progress and the result ----
            var keepSw = new ToggleSwitch { Header = "Keep updating in the background", OnContent = "On: the update goes on when you close this page", OffContent = "Off: the update stops when you close this page", IsOn = !StoreEdition.IsStore && cfg.KeepBgUpdates, Visibility = StoreEdition.IsStore ? Visibility.Collapsed : Visibility.Visible };
            keepSw.Toggled += (_, _) => { cfg.KeepBgUpdates = keepSw.IsOn; SaveSettings(); };
            var keepNote = Caption("A Windows notification shows the progress and tells you when it is done or failed. Move It has to stay running (the tray option in Settings keeps it running).");
            var stopBg = new Button { Content = "Stop the background update", HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed }; ToolStyle(stopBg);
            stopBg.Click += (_, _) => StopBackground();
            async Task RunBg(List<(CheckBox cb, Button b, AppUpd a, TextBlock st, ProgressBar pb)> todo)
            {
                if (bgBusy) { await Msg("An update is already running", "Wait until the background update is finished, or stop it first."); return; }
                bool agreed; try { agreed = await EnsureWingetTerms(); } catch (Exception ex) { UpdLog("terms error: " + ex); agreed = false; }
                if (!agreed) { overallText.Visibility = Visibility.Visible; overallText.Text = "Not started."; return; }
                busy = true; Refresh();
                foreach (var r in todo) { r.cb.IsEnabled = false; r.b.IsEnabled = false; r.st.Text = "Waiting..."; r.pb.Visibility = Visibility.Visible; r.pb.IsIndeterminate = true; r.pb.Value = 0; }
                overallText.Visibility = Visibility.Visible; overallText.Text = "Updating in the background. You can close this page."; stopBg.Visibility = Visibility.Visible;
                var byId = new Dictionary<string, (CheckBox cb, Button b, AppUpd a, TextBlock st, ProgressBar pb)>();
                foreach (var r in todo) byId.TryAdd(r.a.Id, r);
                var jobs = todo.Select(r => new BgJob(r.a.Name, r.a.Id, false, r.a.Available)).ToList();
                var results = await RunBackground("Updating", jobs, (job, text, frac) =>
                {
                    if (!byId.TryGetValue(job.Id, out var r)) return;
                    r.st.Text = text;
                    if (frac is double f) { r.pb.IsIndeterminate = false; r.pb.Value = Math.Clamp(f, 0, 1); } else r.pb.IsIndeterminate = true;
                });
                stopBg.Visibility = Visibility.Collapsed;
                if (results == null) { foreach (var r in todo) { r.cb.IsEnabled = true; r.b.IsEnabled = true; r.pb.Visibility = Visibility.Collapsed; r.st.Text = VerText(r.a); } busy = false; Refresh(); return; }
                foreach (var r in todo)
                {
                    var res = results.FirstOrDefault(x => x.Job.Id == r.a.Id);
                    if (res == null) { r.st.Text = VerText(r.a); r.pb.Visibility = Visibility.Collapsed; r.b.Content = "Update"; r.b.IsEnabled = true; r.cb.IsEnabled = true; continue; }   // not reached: the job was stopped before it
                    r.st.Text = res.Message; r.pb.IsIndeterminate = false; r.pb.Value = res.Ok ? 1 : 0;
                    r.b.Content = res.Ok ? "Done" : res.Cancelled ? "Update" : "Try again"; r.b.IsEnabled = !res.Ok; r.cb.IsEnabled = !res.Ok; if (res.Ok) r.cb.IsChecked = false;
                }
                overallText.Text = bgStatus; busy = false; Refresh();
            }
            if (bgBusy)   // the page was closed and opened again while a background update still runs: show it again
            {
                overallText.Visibility = Visibility.Visible; overallText.Text = "A background update is running: " + bgStatus; stopBg.Visibility = Visibility.Visible;
                bgPoll?.Stop(); bgPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                bgPoll.Tick += (_, _) => { if (bgBusy) overallText.Text = "A background update is running: " + bgStatus; else { overallText.Text = bgStatus; stopBg.Visibility = Visibility.Collapsed; bgPoll?.Stop(); } };
                bgPoll.Start();
            }
            foreach (var a in list)
            {
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var cb = new CheckBox { IsChecked = true, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(cb);
                var icon = AppIcon(a); Grid.SetColumn((FrameworkElement)icon, 1); row.Children.Add(icon);
                var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(new TextBlock { Text = a.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                var st = new TextBlock { Text = VerText(a), Style = (Style)Application.Current.Resources["MiCaption"], Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis };
                var pb = new ProgressBar { Visibility = Visibility.Collapsed, Minimum = 0, Maximum = 1 };
                tx.Children.Add(st); tx.Children.Add(pb); Grid.SetColumn(tx, 2); row.Children.Add(tx);
                var b = new Button { Content = "Update", VerticalAlignment = VerticalAlignment.Center }; ToolStyle(b);
                Grid.SetColumn(b, 3); row.Children.Add(b);
                var r = (cb, b, a, st, pb); rowsUi.Add(r);
                cb.Checked += (_, _) => { if (!syncing) Refresh(); }; cb.Unchecked += (_, _) => { if (!syncing) { syncing = true; selectAll.IsChecked = false; syncing = false; Refresh(); } };
                b.Click += async (_, _) =>
                {
                    if (busy)
                    {
                        if (ReferenceEquals(activeBtn, b)) { running?.Cancel(); return; }   // while this row updates, its button is "Cancel"
                        if (batchRows.Contains(r) || !b.IsEnabled) return;
                        if (pending.Contains(r)) { pending.Remove(r); st.Text = VerText(a); b.Content = "Update"; return; }   // second click on "Queued" takes it out of the line
                        pending.Add(r); st.Text = "Queued. Starts after the update that is running."; b.Content = "Queued"; return;   // this was the dead button: it used to do nothing
                    }
                    if (keepSw.IsOn) { await RunBg(new List<(CheckBox cb, Button b, AppUpd a, TextBlock st, ProgressBar pb)> { r }); return; }
                    if (bgBusy) { await Msg("An update is already running", "Wait until the background update is finished, or stop it first."); return; }
                    busy = true; stopQueue = false;
                    st.Text = "Starting..."; pb.Visibility = Visibility.Visible; pb.IsIndeterminate = true; b.IsEnabled = false;   // feedback at once, before any question
                    Refresh();
                    try
                    {
                        if (!await EnsureWingetTerms()) { st.Text = "Not started. Press Update when you are ready."; pb.Visibility = Visibility.Collapsed; b.IsEnabled = true; return; }
                        await UpdateOne(r);
                        await DrainPending();
                    }
                    catch (Exception ex) { UpdLog("click error: " + ex); st.Text = "Update could not start: " + Plain.Why(ex); pb.Visibility = Visibility.Collapsed; b.Content = "Try again"; b.IsEnabled = true; cb.IsEnabled = true; }
                    finally { busy = false; Refresh(); }
                };
                listPanel.Children.Add(row);
            }
            selectAll.Checked += (_, _) => { if (syncing) return; syncing = true; foreach (var r in rowsUi) if (r.cb.IsEnabled) r.cb.IsChecked = true; syncing = false; Refresh(); };
            selectAll.Unchecked += (_, _) => { if (syncing) return; syncing = true; foreach (var r in rowsUi) if (r.cb.IsEnabled) r.cb.IsChecked = false; syncing = false; Refresh(); };
            go.Click += async (_, _) =>
            {
                if (busy) return;
                var todo = rowsUi.Where(r => r.cb.IsChecked == true && r.b.IsEnabled).ToList();
                if (todo.Count == 0) return;
                if (keepSw.IsOn) { await RunBg(todo); return; }
                if (bgBusy) { await Msg("An update is already running", "Wait until the background update is finished, or stop it first."); return; }
                busy = true; stopQueue = false; Refresh(); overallText.Text = "Starting..."; overallText.Visibility = Visibility.Visible;
                bool agreed; try { agreed = await EnsureWingetTerms(); } catch (Exception ex) { UpdLog("terms error: " + ex); agreed = false; overallText.Text = "Could not ask for permission: " + Plain.Why(ex); }
                if (!agreed) { busy = false; Refresh(); if (overallText.Text == "Starting...") overallText.Text = "Not started."; return; }   // asked once per session; no second question
                overall.Maximum = todo.Count; overall.Value = 0; overall.Visibility = Visibility.Visible; overallText.Visibility = Visibility.Visible;
                int done = 0, ok = 0; batchRows.Clear(); batchRows.AddRange(todo);
                foreach (var r in todo)
                {
                    if (stopQueue) break;   // Cancel pressed (or winget missing): the rest stays untouched
                    overallText.Text = $"Updating {r.a.Name}  ({done + 1} of {todo.Count})";
                    try { if (await UpdateOne(r)) ok++; } catch (Exception ex) { UpdLog("queue error: " + ex); }
                    done++; overall.Value = done;
                }
                batchRows.Clear(); ok += await DrainPending();   // apps queued by single clicks while this ran
                overallText.Text = (stopQueue ? "Stopped: " : "Finished: ") + $"{ok} of {todo.Count} app(s) updated.";
                Toasts.Notify(stopQueue ? "App updates stopped" : "App updates finished", $"{ok} of {todo.Count} app(s) updated.");
                busy = false; Refresh();
            };
            var scanAgain = new Button { Content = "Scan again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(scanAgain); scanAgain.Click += (_, _) => Scan();
            // header: the count on the left, "Select all" on the right, one short line under them
            p.Children.Clear();
            var headRow = new Grid { ColumnSpacing = 12 };
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headRow.Children.Add(new TextBlock { Text = list.Count == 1 ? "1 app update available" : $"{list.Count} app updates available", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(selectAll, 1); headRow.Children.Add(selectAll);
            p.Children.Add(headRow);
            p.Children.Add(Caption("Tick the apps to update. winget installs them from its official source. Windows may ask for permission. Apps not listed are up to date or cannot be checked."));
            ToolTipService.SetToolTip(keepSw, keepNote.Text);   // the long note is a tooltip now: it took a whole screen line
            var foot = new StackPanel { Spacing = 8 };
            foot.Children.Add(keepSw); foot.Children.Add(overall); foot.Children.Add(overallText); foot.Children.Add(stopBg);
            var btnRow = new Grid { ColumnSpacing = 8 };
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btnRow.Children.Add(go); Grid.SetColumn(scanAgain, 1); scanAgain.HorizontalAlignment = HorizontalAlignment.Stretch; btnRow.Children.Add(scanAgain);
            foot.Children.Add(btnRow);
            foot.Children.Add(UpdateLinks());
            Refresh();
            // title + "Select all" on top, the apps in the middle (the ONLY part that scrolls), the buttons fixed at the bottom
            var page = new Grid { RowSpacing = 10, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Center };
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.Children.Add(p);
            var sv = new ScrollViewer { Content = listPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollMode = ScrollMode.Auto };   // no scroll bar line at the side: the wheel and touch still scroll
            Grid.SetRow(sv, 1); page.Children.Add(sv);
            Grid.SetRow(foot, 2); page.Children.Add(foot);
            stage.Content = FixedToolPage(page, 96, 860);
        }

        try
        {
            await ShowToolPage("Auto updater for apps", stage, Scan, () => { lines?.Stop(); bgPoll?.Stop(); work?.Cancel(); running?.Cancel(); });   // a background update (bgCts) is NOT cancelled here
        }
        finally { dialogOpen = false; }
    });
}
