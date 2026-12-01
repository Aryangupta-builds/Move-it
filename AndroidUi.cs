using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Windows.Storage.Streams;

namespace MoveIt;

// ANDROID -> PC MIGRATION screens. The page is AndroidPage (MainWindow.xaml); everything inside is built here in code, one step at a time:
// Connect -> Select data -> Mode (Everything / Essential / Custom) -> Apps -> Accounts -> Review -> Progress -> Summary.
// Written, NOT compiled, NOT tested on a real Android phone. The Android companion app does not exist yet (see ANDROID_PROTOCOL.md).
public sealed partial class MainWindow
{
    enum AStep { HaveApp, GetApp, Connect, Select, Mode, Apps, Accounts, Review, Progress, Summary }

    AStep aStep = AStep.HaveApp;
    AndroidScan aScan = new();
    Preset aPreset = Preset.None;
    string aCode = "", aUrl = "", aPlanJson = "", aErr = "";
    bool aConnected, aScanned, aChecking, aTransfer, aFinished, aCancelled;
    readonly HashSet<AndroidCat> aOpen = new();
    CancellationTokenSource? aCts;
    DispatcherTimer? aTimer;
    long aDone, aTotal; string aFileName = "", aCatKey = ""; int aIdx, aCount; bool aApkViaSite; DateTime aStart, aLastT; long aLastDone; double aSpeedAvg; string aEndMsg = ""; int aFailedReported;
    BitmapImage? aQr, aQrApp, aQrApk;
    const string AppSiteUrl = "https://aryangupta-builds.github.io/Move-it/";   // the download page of the Android app (docs/ folder on GitHub Pages)
    ProgressRing? aBar; TextBlock? aT1, aT2, aT3;
    readonly Dictionary<string, (ProgressBar Bar, TextBlock Cnt, FontIcon Tick, int Total)> aCatRows = new();   // one row per category on the progress screen
    (int Done, int Total, string Name) aAppProg;
    // scan progress sent by the phone (companion app) and the choice the person already made on the phone
    bool aPhoneChose, aScanning, aScanTablet; int aScanPct; string aScanText = "", aScanStage = "";
    TextBlock? aSpT, aSpS; ProgressBar? aSpBar;
    bool aCable => linkActive && useCable;   // the Wireless / Cable choice made before this screen

    // ---------- entry ----------
    // opened from Receive > Android phone or tablet > Android migration (RxAndroidMigrate_Click)

    void StartAndroid()
    {
        StopAll();
        aScan = new AndroidScan(); aPreset = Preset.None; aStep = AStep.HaveApp; aConnected = aScanned = aChecking = aTransfer = aFinished = aCancelled = false;
        aGenerated = aSpinning = false; aPlanJson = ""; aErr = ""; aPhoneChose = aScanning = aScanTablet = false; aScanPct = 0; aScanText = aScanStage = ""; aOpen.Clear(); aDone = aTotal = 0; aEndMsg = ""; aFailedReported = 0; aCode = RandomNumberGenerator.GetInt32(1000000).ToString("D6");
        aUrl = $"http://{Net.LocalIp()}:{WebShare.Port}/?c={aCode}";
        Action<RxEvent> raise = ev => DispatcherQueue.TryEnqueue(() => OnAndroidEvent(ev));
        Action<Prog> prog = p => OnAndroidProg(p);
        try
        {
            web = new WebShare(aCode, dest, DeviceName, raise, prog) { AskPair = AskPairAsync, Cable = aCable, ScanProgress = (pct, text, tablet, stage) => DispatcherQueue.TryEnqueue(() => OnAndroidScanProg(pct, text, tablet, stage)), ScanReceived = json => DispatcherQueue.TryEnqueue(() => OnAndroidScan(json)), PlanProvider = () => aPlanJson == "" ? "{\"ready\":false}" : aPlanJson };
            web.Start();
        }
        catch (Exception ex) { web = null; aErr = "Could not start the connection: " + ex.Message; }
        RenderAndroid(); _ = LoadAndroidQr();
    }

    async Task LoadAndroidQr()
    {
        try
        {
            var png = new PngByteQRCode(new QRCodeGenerator().CreateQrCode(aUrl, QRCodeGenerator.ECCLevel.Q)).GetGraphic(8);
            var ms = new InMemoryRandomAccessStream(); await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
            var bi = new BitmapImage(); await bi.SetSourceAsync(ms); aQr = bi;
            var png2 = new PngByteQRCode(new QRCodeGenerator().CreateQrCode(AppSiteUrl, QRCodeGenerator.ECCLevel.M)).GetGraphic(6);
            var ms2 = new InMemoryRandomAccessStream(); await ms2.WriteAsync(png2.AsBuffer()); ms2.Seek(0);
            var bi2 = new BitmapImage(); await bi2.SetSourceAsync(ms2); aQrApp = bi2;
            // the app file is inside this copy of MOVE IT: a second code downloads it straight from this laptop (same Wi-Fi, no internet needed)
            if (WebShare.ApkPath() != null)
            {
                var png3 = new PngByteQRCode(new QRCodeGenerator().CreateQrCode($"http://{Net.LocalIp()}:{WebShare.Port}/moveit.apk?c={aCode}", QRCodeGenerator.ECCLevel.M)).GetGraphic(6);
                var ms3 = new InMemoryRandomAccessStream(); await ms3.WriteAsync(png3.AsBuffer()); ms3.Seek(0);
                var bi3 = new BitmapImage(); await bi3.SetSourceAsync(ms3); aQrApk = bi3;
            }
            if (aStep == AStep.Connect || aStep == AStep.GetApp) RenderAndroid();
        }
        catch { }
    }

    // ---------- events from the phone ----------
    void OnAndroidEvent(RxEvent ev)
    {
        if (current != AndroidPage) return;
        switch (ev.State)
        {
            case RxState.Connected:
                if (web != null && web.Companion && (aStep == AStep.HaveApp || aStep == AStep.GetApp)) aStep = AStep.Connect;   // the app connected already: no need to ask about it
                aConnected = true; if (!aScanned) aScan.DeviceName = ev.Device;
                // the MOVE IT app just paired: show the scanning animation on this laptop at once (the phone starts scanning right away too)
                if (web != null && web.Companion && !aScanned && !aTransfer && aStep == AStep.Connect && !aScanning) { aScanning = true; aErr = ""; aScanPct = 0; aScanText = "Getting ready…"; aScanStage = "scan"; aScanTablet = ev.DeviceType == "Tablet"; }
                break;
            case RxState.Disconnected: aConnected = false; if (aScanning && !aScanned) { aScanning = false; aErr = "The phone stopped answering during the scan. Open the MOVE IT app on the phone and connect again."; } if (aTransfer && !aFinished) { aFinished = true; aEndMsg = "The phone disconnected during the transfer. What arrived is kept."; aTransfer = false; aStep = AStep.Summary; } break;
            case RxState.Complete: aFinished = true; aTransfer = false; aEndMsg = ev.Message; aStep = AStep.Summary; AndroidReport(ev, "Completed"); break;
            case RxState.Cancelled: aFinished = true; aTransfer = false; aCancelled = true; aEndMsg = ev.Message; aStep = AStep.Summary; AndroidReport(ev, "Cancelled"); break;
            case RxState.Failed: aFinished = true; aTransfer = false; aEndMsg = ev.Message; aStep = AStep.Summary; AndroidReport(ev, "Failed"); break;
        }
        RenderAndroid();
    }

    // saves a report (shown inside MoveIt: History, or Settings > Open reports) for an Android migration
    void AndroidReport(RxEvent ev, string status)
    {
        try
        {
            int ok = ev.Files?.Count ?? 0, bad = ev.Problems?.Count ?? 0;
            long bytes = ev.Total > 0 ? ev.Total : (ev.Files?.Sum(f => f.Size) ?? 0);
            SaveSimpleReport("Android migration", string.IsNullOrEmpty(aScan.DeviceName) ? "Android device" : aScan.DeviceName, DeviceName, aStart == default ? DateTime.Now : aStart.ToLocalTime(), Math.Max(aCount, ok + bad), ok, bad, null, bytes, status, ev.Problems, web?.PhoneSpeed);
        }
        catch { }
    }

    void OnAndroidScan(string json)
    {
        if (current != AndroidPage || aTransfer) return;
        var s = AndroidPlanner.ParseScan(json);
        if (s == null) { aErr = "The phone sent a scan that MoveIt could not read."; RenderAndroid(); return; }
        aScan = s; aScanned = true; aScanning = false; aConnected = true; aErr = ""; aPreset = Preset.None;
        var chosen = AndroidPlanner.ParseChosen(json);
        if (chosen != null)
        {
            // the person already chose on the phone: do not ask again, go straight to the next real step
            foreach (var c in aScan.Cats)
            {
                bool can = c.Transferable || (c.Id == AndroidCat.Accounts && aScan.Accounts.Count > 0) || (c.Id == AndroidCat.Apps && aScan.Apps.Count > 0);
                c.Selected = can && chosen.Contains(c.Key);
            }
            aPhoneChose = true; aPreset = Preset.Custom;
            if (aStep == AStep.Connect) { aStep = NextAfterMode(); if (aStep == AStep.Apps) _ = CheckApps(); }
        }
        else
        {
            aPhoneChose = false;
            foreach (var c in aScan.Cats) c.Selected = c.Transferable;
            aPreset = Preset.Everything; AndroidPlanner.Apply(aScan, Preset.Everything);   // same as the phone used to do: "Everything" is ticked first
            if (aStep == AStep.Connect) aStep = AStep.Mode;
        }
        RenderAndroid();
    }

    // live scan progress from the phone: icon animation + percent (no full redraw for every update)
    void OnAndroidScanProg(int pct, string text, bool tablet, string stage)
    {
        if (current != AndroidPage || aScanned || aTransfer) return;
        if (aStep == AStep.HaveApp || aStep == AStep.GetApp) aStep = AStep.Connect;
        if (aStep != AStep.Connect) return;
        bool first = !aScanning;
        aScanning = true; aConnected = true; aErr = ""; aScanPct = pct; aScanText = text; aScanTablet = tablet; aScanStage = stage;
        if (first || aSpT == null) { RenderAndroid(); return; }
        aSpT.Text = $"{pct}%"; if (aSpBar != null) aSpBar.Value = pct; if (aSpS != null) aSpS.Text = ScanLine();
    }

    string ScanLine() => aScanStage == "perm" ? "Waiting for you to allow access on the phone…"
        : aScanStage == "choose" ? "Scan finished. Opening the list of what you can move…" : aScanText == "" ? "Scanning…" : aScanText;

    void OnAndroidProg(Prog p)
    {
        TrayProgress("receiving from phone", p);
        aDone = p.Done; aTotal = p.Total; aFileName = p.File; aIdx = p.Index; aCount = p.Count; aCatKey = web?.CurCat ?? "";
    }

    // ---------- navigation ----------
    async Task AndroidBack()
    {
        if (aStep == AStep.Progress && aTransfer) { await AndroidCancel(); return; }
        if (aFinished && (aStep == AStep.Apps || aStep == AStep.Accounts)) { aStep = AStep.Summary; RenderAndroid(); return; }
        switch (aStep)
        {
            case AStep.HaveApp: case AStep.Mode: StopAll(); ShowPage(RxAndroidPage); return;
            case AStep.GetApp: aStep = AStep.HaveApp; break;
            case AStep.Connect: aStep = AStep.HaveApp; break;
            case AStep.Select: aStep = AStep.Mode; break;   // the Custom list goes back to the three options
            case AStep.Apps: case AStep.Accounts: case AStep.Review:
                {
                    var prev = Before(aStep);
                    if (prev == AStep.Mode && aPhoneChose) { StopAll(); ShowPage(RxAndroidPage); return; }   // the choice was made on the phone: there is no Mode screen to go back to
                    aStep = prev; break;
                }
            case AStep.Summary: StopAll(); ShowPage(HomePage); return;
        }
        RenderAndroid();
    }

    async Task AndroidNext()
    {
        switch (aStep)
        {
            case AStep.Select: case AStep.Mode:
                if (aPreset == Preset.None) { await Msg("Choose an option", "Pick Everything, Just accounts and contacts, or Custom first."); return; }
                aStep = NextAfterMode(); if (aStep == AStep.Apps) _ = CheckApps(); break;
            case AStep.Apps:
                if (aChecking) return;
                if (!await AskInstall()) return;
                aStep = aFinished ? AStep.Summary : aScan.Cat(AndroidCat.Accounts).Selected && aScan.Accounts.Count > 0 ? AStep.Accounts : AStep.Review; break;
            case AStep.Accounts: aStep = aFinished ? AStep.Summary : AStep.Review; break;
            case AStep.Review: await AndroidStart(); return;
        }
        RenderAndroid();
    }

    AStep Before(AStep step)
    {
        bool apps = aScan.Cat(AndroidCat.Apps).Selected && aScan.Apps.Count > 0, acc = aScan.Cat(AndroidCat.Accounts).Selected && aScan.Accounts.Count > 0;
        var first = aPreset == Preset.Custom ? AStep.Select : AStep.Mode;   // the page the person chose on
        return step switch { AStep.Apps => first, AStep.Accounts => apps ? AStep.Apps : first, AStep.Review => acc ? AStep.Accounts : apps ? AStep.Apps : first, _ => AStep.Mode };
    }

    AStep NextAfterMode() => aScan.Cat(AndroidCat.Apps).Selected && aScan.Apps.Count > 0 ? AStep.Apps
        : aScan.Cat(AndroidCat.Accounts).Selected && aScan.Accounts.Count > 0 ? AStep.Accounts : AStep.Review;

    // ---------- start / cancel ----------
    async Task AndroidStart()
    {
        var sum = AndroidPlanner.Summarize(aScan);
        if (!aScan.Companion) { await Msg("Companion app needed", "A browser connection cannot send scanned categories. Open the MOVE IT Android Companion App and scan the QR code again."); return; }
        if (sum.FileCount == 0) { await Msg("Nothing to transfer", "No file category is selected. Accounts and apps are guidance only and need no transfer."); return; }
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(dest));
            if (root != null && new DriveInfo(root).AvailableFreeSpace < sum.Bytes + sum.Bytes / 20 + (64L << 20))
            { await Msg("Not enough space", $"The migration needs about {Fmt(sum.Bytes)} (+5 %) but the drive {root} has less free space. Free some space or untick categories."); return; }
        }
        catch { }
        if (!await Confirm("Start migration?", $"{sum.CategoryCount} categories, {sum.FileCount} files, {Fmt(sum.Bytes)}.\nEstimated time: {AndroidPlanner.Eta(sum.Eta)}.\nFiles are saved to: {Path.Combine(dest, "Android-Migration")}\nNothing on your Android phone is changed or deleted.", "Start migration", "Back")) return;
        try { Directory.CreateDirectory(Path.Combine(dest, "Android-Migration")); } catch { }
        aPlanJson = AndroidPlanner.PlanJson(aScan, true);
        aTransfer = true; aFinished = false; aCancelled = false; aDone = 0; aTotal = sum.Bytes; aStart = DateTime.UtcNow; aLastT = default; aLastDone = 0; aSpeedAvg = 0; aStep = AStep.Progress;
        aTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; aTimer.Tick -= AndroidTick; aTimer.Tick += AndroidTick; aTimer.Start();
        RenderAndroid();
    }

    async Task AndroidCancel()
    {
        if (!await Confirm("Cancel the migration?", "Files that already arrived are kept. The file in progress is deleted. Nothing on the phone is changed.", "Cancel migration", "Keep going")) return;
        web?.CancelTransfer();
    }

    void AndroidTick(object? s, object e)
    {
        if (aStep != AStep.Progress || aBar == null) { if (aStep != AStep.Progress) aTimer?.Stop(); return; }
        double pct = aTotal > 0 ? Math.Min(100, 100.0 * aDone / aTotal) : 0;
        var secs = Math.Max((DateTime.UtcNow - aStart).TotalSeconds, 0.5);
        // speed of the last few seconds (moving average): the since-start average made the time left look far too long at the start and after pauses
        var nowT = DateTime.UtcNow;
        if (aLastT == default) { aLastT = nowT; aLastDone = aDone; }
        else if ((nowT - aLastT).TotalSeconds >= 1.0) { double inst = Math.Max(0, aDone - aLastDone) / (nowT - aLastT).TotalSeconds; aSpeedAvg = aSpeedAvg <= 0 ? inst : aSpeedAvg * 0.8 + inst * 0.2; aLastT = nowT; aLastDone = aDone; }
        double speed = aSpeedAvg > 0 ? aSpeedAvg : aDone / secs;
        if (aDone > 4 << 20) AndroidPlanner.SpeedBytesPerSec = speed;   // next estimate uses the real speed
        var left = speed > 1 ? TimeSpan.FromSeconds(Math.Max(0, aTotal - aDone) / speed) : TimeSpan.Zero;
        aBar.Value = pct;
        if (aT1 != null) aT1.Text = $"{pct:0}%";
        if (aT2 != null) aT2.Text = $"{Fmt(aDone)} of {Fmt(aTotal)}" + (aCount > 0 ? $"\nFile {aIdx} of {aCount}  •  {Math.Max(0, aCount - aIdx)} remaining" : "") + (aFileName != "" ? $"\n{aFileName}" : "");
        if (aT3 != null) aT3.Text = $"{(aCable ? "USB cable" : "Wireless")}  •  {Fmt(speed)}/s  •  about {AndroidPlanner.Eta(left)} left";
        var st = web?.CatStats();
        if (st != null) foreach (var kv in aCatRows)
        {
            if (!st.TryGetValue(kv.Key, out var v)) continue;
            int d = Math.Min(v.Ok + v.Failed, kv.Value.Total);
            kv.Value.Bar.Value = d; kv.Value.Cnt.Text = d >= kv.Value.Total ? $"{kv.Value.Total}" : $"{d} / {kv.Value.Total}";
            kv.Value.Tick.Visibility = d >= kv.Value.Total ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ---------- apps ----------
    async Task CheckApps()
    {
        if (aChecking || aScan.Apps.Count == 0) return;
        aChecking = true; aCts?.Cancel(); aCts = new CancellationTokenSource(); var ct = aCts.Token;
        var todo = aScan.Apps.Where(a => a.Win == AppWin.Unchecked || a.Win == AppWin.Checking).ToList();
        var pr = new Progress<(int Done, int Total, string Name)>(v => { aAppProg = v; if (aStep == AStep.Apps) RenderAndroid(); });
        try { await AppMatcher.CheckAsync(todo, pr, ct); }
        catch (OperationCanceledException) { foreach (var a in todo.Where(x => x.Win == AppWin.Checking)) a.Win = AppWin.Unchecked; }
        aChecking = false; if (aStep == AStep.Apps) RenderAndroid();
    }

    async Task<bool> AskInstall()
    {
        var pick = aScan.Apps.Where(a => a.Selected && a.Installable && !a.AlreadyHere).ToList();
        foreach (var a in aScan.Apps.Where(a => a.Selected && a.AlreadyHere)) a.Result = AppResult.AlreadyInstalled;
        foreach (var a in aScan.Apps.Where(a => !a.Selected && a.Result == AppResult.None)) a.Result = a.Installable ? AppResult.Skipped : a.Win == AppWin.NotFound ? AppResult.NoVersion : AppResult.ManualRequired;
        if (pick.Count == 0) return true;
        if (dialogOpen) return false;
        dialogOpen = true; ContentDialogResult r;
        try
        {
            r = await new ContentDialog
            {
                Title = "Install compatible Windows applications?",
                Content = new TextBlock { Text = $"MOVE IT found Windows versions of {pick.Count} application(s) installed on your Android device.\n\nWould you like to install them on this PC?\n\nInstallation uses winget (official sources) in a separate window. You see and accept every agreement yourself. Some apps may ask for administrator approval. You can skip any app.", TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "Install Selected Apps", SecondaryButtonText = "Review Applications", CloseButtonText = "Skip for Now", DefaultButton = ContentDialogButton.Secondary,
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
        }
        finally { dialogOpen = false; }
        if (r == ContentDialogResult.Secondary) return false;   // stay on the app list
        if (r != ContentDialogResult.Primary) { foreach (var a in pick) { a.Result = AppResult.Skipped; a.ResultNote = "Skipped for now."; } return true; }
        aCts?.Cancel(); aCts = new CancellationTokenSource(); int n = 0;
        foreach (var a in pick)
        {
            ShowToolStatus($"Installing {a.Name} ({++n}/{pick.Count})…", (n - 1) * 100.0 / pick.Count);
            await AppMatcher.InstallAsync(a, aCts.Token);
        }
        HideToolStatus(); return true;
    }

    // ---------- small UI helpers ----------
    static Style Sty(string k) => (Style)Application.Current.Resources[k];
    static TextBlock ATb(string t, string style = "MiBody", double op = 1, bool wrap = true) => new() { Text = t, Style = Sty(style), Opacity = op, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
    static Border ACard(UIElement child, double pad = 18) { var b = new Border { Style = Sty("GlassCard"), Padding = new Thickness(pad), Child = child }; return b; }
    // each category gets its own colour (photos pink, videos violet, music teal ...) so the list is not one flat blue
    static string TileKey(string id) => id switch { "images" => "TilePink", "videos" => "TileViolet", "audio" => "TileTeal", "contacts" => "TileGreen", "documents" => "TileAmber", _ => "TileBlue" };
    static Border ATile(string glyph, string brushKey = "TileBlue", double size = 40) => new() { Width = size, Height = size, CornerRadius = new CornerRadius(size / 3), Background = (Brush)Application.Current.Resources[brushKey], VerticalAlignment = VerticalAlignment.Center, Child = new FontIcon { Glyph = glyph, FontSize = size * 0.45, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } };
    static Button ABtn(string text, Action a, bool accent = false)
    {
        var b = new Button { Content = text, Style = accent ? Sty("MiPrimaryButton") : Sty("MiButton") }; b.Click += (_, _) => a(); return b;
    }
    static void AName(DependencyObject o, string n) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(o, n);

    // ---------- render ----------
    void RenderAndroid()
    {
        if (AndroidBody == null) return;
        aBar = null; aT1 = aT2 = aT3 = null; aSpT = aSpS = null; aSpBar = null;
        var sum = AndroidPlanner.Summarize(aScan);
        AndroidBody.Children.Clear();
        var pageTitle = ATb(aStep switch
        {
            AStep.HaveApp => "MOVE IT app on your phone", AStep.GetApp => "Get the MOVE IT app", AStep.Connect => "Connect your Android phone", AStep.Select => "Custom", AStep.Mode => "Select data to transfer",
            AStep.Apps => "Windows versions of your apps", AStep.Accounts => "Set up your accounts", AStep.Review => "Review before you start",
            AStep.Progress => "Moving your data…", _ => aCancelled ? "Migration cancelled" : "Migration finished"
        }, "MiTitle");
        if (aStep == AStep.HaveApp || aStep == AStep.GetApp) { pageTitle.HorizontalAlignment = HorizontalAlignment.Center; pageTitle.TextAlignment = TextAlignment.Center; }
        AndroidBody.Children.Add(pageTitle);
        if (aStep != AStep.HaveApp && aStep != AStep.GetApp && aStep != AStep.Connect && aStep != AStep.Progress && aStep != AStep.Summary)
        {
            AndroidBody.Children.Add(ATb(aScan.DeviceName == "" ? "Android device" : aScan.DeviceName, "MiSubhead"));
            AndroidBody.Children.Add(ATb($"{(aConnected ? "Connected" : "Not connected")}  •  {(aScanned ? "Scan complete" : "Not scanned")}  •  Selected: {Fmt(sum.Bytes)}  •  Estimated time: {AndroidPlanner.Eta(sum.Eta)}", "MiCaption"));
        }
        if (aErr != "") AndroidBody.Children.Add(ACard(ATb(aErr, "MiBody"), 14));
        switch (aStep)
        {
            case AStep.HaveApp: RenderHaveApp(); break;
            case AStep.GetApp: RenderGetApp(); break;
            case AStep.Connect: RenderConnect(); break;
            case AStep.Select: RenderSelect(); break;
            case AStep.Mode: RenderMode(sum); break;
            case AStep.Apps: RenderApps(); break;
            case AStep.Accounts: RenderAccounts(); break;
            case AStep.Review: RenderReview(sum); break;
            case AStep.Progress: RenderProgressView(); break;
            case AStep.Summary: RenderSummary(); break;
        }
        RenderAndroidFooter();
    }

    void RenderAndroidFooter()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 24) };
        if (aStep == AStep.Progress) { if (aTransfer) row.Children.Add(ABtn("Cancel migration", () => _ = AndroidCancel())); }
        else if (aStep == AStep.Summary) { row.Children.Add(ABtn("Done", () => { StopAll(); ShowPage(HomePage); }, true)); }
        else
        {
            row.Children.Add(ABtn(aStep == AStep.HaveApp || aStep == AStep.Mode ? "Cancel" : "Back", () => _ = AndroidBack()));
            if (aStep == AStep.GetApp) { }   // the connection code is generated on the screen itself (right side)
            else if (aStep != AStep.Connect && aStep != AStep.HaveApp) row.Children.Add(ABtn(aStep == AStep.Review ? "Start migration" : "Next", () => _ = AndroidNext(), true));
        }
        AndroidBody.Children.Add(row);
    }

    static StackPanel StepHead(string n, string title)
    {
        var h = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        h.Children.Add(new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"], Child = new TextBlock { Text = n, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        h.Children.Add(ATb(title, "MiSubhead", 1, false));
        return h;
    }

    // one big choice tile: icon, title, one line (used on the "is the app installed" screen)
    Button ChoiceTile(string glyph, string title, string line, Action click, bool accent)
    {
        var s = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 380 };
        s.Children.Add(ATile(glyph, accent ? "TileGreen" : "TileBlue", 64));
        s.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
        s.Children.Add(new TextBlock { Text = line, FontSize = 12.5, Opacity = 0.75, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
        var b = new Button { Content = s, Style = Sty("MiButton"), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(24, 28, 24, 28), CornerRadius = new CornerRadius(20), MinHeight = 210 };
        b.Click += (_, _) => click(); return b;
    }

    // 0) first question: is the MOVE IT Android Companion app already on the phone?
    void RenderHaveApp()
    {
        var q = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 700 };
        q.Children.Add(new TextBlock { Text = "Is the MOVE IT Android Companion app already installed on your phone or tablet?", Style = Sty("MiHeading"), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
        q.Children.Add(new TextBlock { Text = "The app scans the phone and sends your data to this laptop. A phone browser alone cannot do a complete migration.", Style = Sty("MiBody"), Opacity = 0.8, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
        AndroidBody.Children.Add(q);
        var g = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 8, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var yes = ChoiceTile("\uE73E", "Yes, it is installed", "Continue and connect this laptop to the app.", () => { aStep = AStep.Connect; RenderAndroid(); }, true);
        var no = ChoiceTile("\uE896", "No, I need the app", "Show a code to download and install it.", () => { aStep = AStep.GetApp; RenderAndroid(); }, false);
        Grid.SetColumn(yes, 0); Grid.SetColumn(no, 1); g.Children.Add(yes); g.Children.Add(no);
        AndroidBody.Children.Add(g);
    }

    // 0b) get the app: LEFT = the app download code (laptop or website). RIGHT = the connection code, hidden behind a frosted veil until the person taps "Generate connection QR"
    bool aGenerated, aSpinning;
    void RenderGetApp()
    {
        bool both = aQrApk != null && aQrApp != null;
        bool useSite = aQrApk == null || (aApkViaSite && aQrApp != null);
        var left = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        left.Children.Add(StepHead("1", "Install the app"));
        left.Children.Add(ATb("Scan this code with the phone's camera, download the app and open the downloaded file to install it. Android may ask you to allow installs from this source; the download page explains every step.", "MiCaption"));
        var img = useSite ? aQrApp : aQrApk;
        if (img != null)
        {
            left.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(18), Padding = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Center, Child = new Image { Source = img, Width = 230, Height = 230 } });
            left.Children.Add(ATb(useSite ? "Download page (the phone needs internet)" : "Download from this laptop (same Wi-Fi, no internet needed)", "MiCaption", 0.8));
            if (useSite) left.Children.Add(ATb(AppSiteUrl.Replace("https://", ""), "MiCaption", 0.7));
        }
        else left.Children.Add(ATb("Preparing the code…", "MiCaption", 0.7));
        if (both) left.Children.Add(ABtn(useSite ? "Use the laptop download instead" : "Use the website instead", () => { aApkViaSite = !aApkViaSite; RenderAndroid(); }));

        var right = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        right.Children.Add(StepHead("2", "Connect the app"));
        if (aGenerated)
        {
            right.Children.Add(ATb("Open the MOVE IT app, tap Scan QR Code and scan this code.", "MiCaption"));
            if (aQr != null) right.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(18), Padding = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Center, Child = new Image { Source = aQr, Width = 230, Height = 230 } });
            right.Children.Add(ManualPairingCard());
            right.Children.Add(ATb(aCable ? "Waiting for your phone… (USB cable and USB tethering needed)" : "Waiting for your phone… (same Wi-Fi needed)", "MiCaption", 0.8));
        }
        else
        {
            right.Children.Add(ATb("When the app is installed, tap below to show the connection code.", "MiCaption"));
            var box = new Grid { Width = 254, Height = 254, HorizontalAlignment = HorizontalAlignment.Center };
            // the real code only shines through very faintly under the veil (cannot be scanned), so it looks blurred
            box.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(18), Child = aQr != null ? new Image { Source = aQr, Width = 230, Height = 230, Opacity = 0.22 } : null });
            box.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White) { Opacity = 0.7 }, CornerRadius = new CornerRadius(18) });
            var spin = new RotateTransform();
            var icon = new FontIcon { Glyph = "\uE72C", FontSize = 34, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5), RenderTransform = spin, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) };
            var inner = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            inner.Children.Add(icon);
            inner.Children.Add(new TextBlock { Text = "Generate connection QR", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 170 });
            var btn = new Button { Content = inner, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(16) };
            btn.Click += (s, e) =>
            {
                if (aSpinning) return;
                aSpinning = true;
                var an = new DoubleAnimation { From = 0, To = 360, Duration = new Duration(TimeSpan.FromMilliseconds(700)) };
                Storyboard.SetTarget(an, spin); Storyboard.SetTargetProperty(an, "Angle");
                var sb = new Storyboard(); sb.Children.Add(an);
                sb.Completed += (s2, e2) => { aSpinning = false; aGenerated = true; RenderAndroid(); };
                sb.Begin();
            };
            box.Children.Add(btn);
            right.Children.Add(box);
        }

        var g = new Grid { ColumnSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var lc = ACard(left, 24); var rc = ACard(right, 24); lc.HorizontalAlignment = rc.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(lc, 0); Grid.SetColumn(rc, 1); g.Children.Add(lc); g.Children.Add(rc);
        AndroidBody.Children.Add(g);
    }

    // manual pairing: three clearly labelled values (what the phone asks for)
    Border ManualPairingCard()
    {
        var g = new Grid { ColumnSpacing = 18, RowSpacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Row(int r, string k, string v)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var kt = ATb(k, "MiCaption", 0.75); Grid.SetRow(kt, r); Grid.SetColumn(kt, 0); g.Children.Add(kt);
            var vt = new TextBlock { Text = v, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), IsTextSelectionEnabled = true };
            Grid.SetRow(vt, r); Grid.SetColumn(vt, 1); g.Children.Add(vt);
        }
        Row(0, "IP address", Net.LocalIp()); Row(1, "Port", WebShare.Port.ToString()); Row(2, "Pairing code", aCode);
        var sp = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(ATb("No camera? Type these three values in the MOVE IT app instead:", "MiCaption", 0.9));
        sp.Children.Add(g);
        return new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 14, 20, 16), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = 0.4 }, Child = sp, HorizontalAlignment = HorizontalAlignment.Center };
    }

    // 1) connect
    void RenderConnect()
    {
        if (aScanning) { RenderScanning(); return; }
        var p = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        p.Children.Add(ATb(aCable
            ? "1. Connect the phone to this laptop with a USB data cable and turn on USB tethering.\n2. Open the MOVE IT app on the phone and tap Scan QR from the laptop, then scan this code.\n3. The phone scans itself and this screen shows it. Choose what to move here on the laptop, then press Start migration here."
            : "1. Open the MOVE IT app on the phone and tap Scan QR from the laptop, then scan this code.\n2. The phone scans itself and this screen shows it. Choose what to move here on the laptop, then press Start migration here.\n3. Allow only the permissions you want to use.", "MiBody"));
        if (aQr != null) p.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(20), Padding = new Thickness(14), HorizontalAlignment = HorizontalAlignment.Center, Child = new Image { Source = aQr, Width = 220, Height = 220 } });
        p.Children.Add(ManualPairingCard());
        p.Children.Add(ATb(web != null && web.Companion ? "Companion app connected. Waiting for its scan…" : aConnected ? "A phone BROWSER connected. A browser cannot scan the phone: install the companion app, or use the browser transfer below." : aCable ? "Waiting for your phone… (USB cable and USB tethering needed)" : "Waiting for your phone… (same WiFi needed)", "MiCaption"));
        AndroidBody.Children.Add(ACard(p));
        var fb = new StackPanel { Spacing = 8 };
        fb.Children.Add(ATb("No companion app yet?", "MiSubhead"));
        fb.Children.Add(ATb("A phone browser cannot list your apps, accounts, contacts or messages, so MOVE IT will not pretend it can. You can still send photos, videos and files you pick yourself with the normal browser transfer.", "MiCaption"));
        fb.Children.Add(ABtn("Use browser transfer instead", () => { StartReceiving(true); }));
        AndroidBody.Children.Add(ACard(fb));
    }

    // 1b) the phone is scanning itself: phone or tablet picture, moving scan line, rings and the percent the phone reports
    void RenderScanning()
    {
        var p = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        p.Children.Add(ScanAnim(aScanTablet));
        p.Children.Add(ATb(aScanTablet ? "Scanning the tablet" : "Scanning the phone", "MiHeading"));
        aSpT = ATb($"{aScanPct}%", "MiTitle"); aSpT.HorizontalAlignment = HorizontalAlignment.Center; p.Children.Add(aSpT);
        aSpBar = new ProgressBar { Maximum = 100, Value = aScanPct, MinWidth = 260, CornerRadius = new CornerRadius(4) }; p.Children.Add(aSpBar);
        aSpS = ATb(ScanLine(), "MiBody", 0.9); aSpS.HorizontalAlignment = HorizontalAlignment.Center; aSpS.TextAlignment = TextAlignment.Center; p.Children.Add(aSpS);
        p.Children.Add(ATb("Nothing is sent yet. The phone only counts what it has; you choose what to move.", "MiCaption", 0.7));
        AndroidBody.Children.Add(ACard(p, 24));
    }

    static void Anim(Storyboard sb, DependencyObject target, string prop, double from, double to, double secs, double begin, bool reverse = false)
    {
        var a = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromSeconds(secs), BeginTime = TimeSpan.FromSeconds(begin), AutoReverse = reverse, RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(a, target); Storyboard.SetTargetProperty(a, prop); sb.Children.Add(a);
    }

    // phone (tall, narrow) or tablet (wider, bigger) outline with pulsing rings and a scan line
    static UIElement ScanAnim(bool tablet)
    {
        var accent = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 56, 189, 248));
        var g = new Grid { Width = 230, Height = 230, HorizontalAlignment = HorizontalAlignment.Center };
        var sb = new Storyboard();
        for (int i = 0; i < 3; i++)
        {
            var sc = new ScaleTransform { ScaleX = 0.45, ScaleY = 0.45 };
            var ring = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 230, Height = 230, StrokeThickness = 2, Stroke = accent, Opacity = 0, IsHitTestVisible = false,
                RenderTransform = sc, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5)
            };
            g.Children.Add(ring);
            Anim(sb, sc, "ScaleX", 0.45, 1, 2.4, i * 0.8); Anim(sb, sc, "ScaleY", 0.45, 1, 2.4, i * 0.8); Anim(sb, ring, "Opacity", 0.7, 0, 2.4, i * 0.8);
        }
        double w = tablet ? 130 : 86, h = tablet ? 162 : 160;
        var line = new Border { Height = 3, Background = accent, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 10, 6, 0), RenderTransform = new TranslateTransform() };
        Anim(sb, line.RenderTransform, "Y", 0, h - 30, 1.3, 0, true);
        var inner = new Grid();
        double lw = w * 0.5;   // the MOVE IT logo sits in the middle of the phone (same picture as on the phone's own scan screen)
        inner.Children.Add(new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/logo.png")), Width = lw, Height = lw, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        inner.Children.Add(new Border { Width = 24, Height = 4, CornerRadius = new CornerRadius(2), Background = accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 0, 0) });
        inner.Children.Add(line);
        g.Children.Add(new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(tablet ? 12 : 18), BorderThickness = new Thickness(3), BorderBrush = accent,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 23, 24, 28)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = inner
        });
        g.Loaded += (_, _) => sb.Begin();
        g.Unloaded += (_, _) => sb.Stop();
        return g;
    }

    // 2) select data (screen 1)
    void RenderSelect()
    {
        foreach (var c in aScan.Cats)
        {
            var cat = c; bool can = cat.Transferable || (cat.Id == AndroidCat.Accounts && aScan.Accounts.Count > 0) || (cat.Id == AndroidCat.Apps && aScan.Apps.Count > 0);
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var cb = new CheckBox { IsChecked = cat.Selected && can, IsEnabled = can, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            cb.Click += (_, _) => { cat.Selected = cb.IsChecked == true; aPreset = Preset.Custom; RenderAndroid(); };
            AName(cb, $"Select {cat.Title}");
            g.Children.Add(cb);
            var tile = ATile(cat.Glyph, TileKey(cat.Key)); Grid.SetColumn(tile, 1); g.Children.Add(tile);
            var mid = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(ATb(cat.Title, "MiSubhead"));
            mid.Children.Add(ATb(can ? RowNote(cat) : AndroidPlanner.Why(cat), "MiCaption"));
            Grid.SetColumn(mid, 2); g.Children.Add(mid);
            var size = ATb(cat.Transferable && Capabilities.SendsFiles(cat.Id) ? Fmt(cat.SelBytes) : "", "MiBody", 0.85); size.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(size, 3); g.Children.Add(size);
            var arrow = new Button { Content = new FontIcon { Glyph = aOpen.Contains(cat.Id) ? "\uE70E" : "\uE70D", FontSize = 14 }, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
            arrow.Click += (_, _) => { if (!aOpen.Add(cat.Id)) aOpen.Remove(cat.Id); RenderAndroid(); };
            AName(arrow, $"Details for {cat.Title}");
            Grid.SetColumn(arrow, 4); g.Children.Add(arrow);
            var col = new StackPanel { Spacing = 8 }; col.Children.Add(g);
            if (aOpen.Contains(cat.Id)) col.Children.Add(RenderDetails(cat));
            AndroidBody.Children.Add(ACard(col, 14));
        }
        var sum = AndroidPlanner.Summarize(aScan);
        foreach (var w in sum.Warnings) AndroidBody.Children.Add(ATb("⚠ " + w, "MiCaption", 0.85));
    }

    static string RowNote(AndroidCategory c) => c.Id switch
    {
        AndroidCat.Accounts => "Setup guidance only. No passwords are moved.",
        AndroidCat.Apps => "Only checked for Windows versions.",
        _ => $"{c.Count} item(s)" + (c.Support == Support.Partial ? "  •  partly supported" : "")
    };

    UIElement RenderDetails(AndroidCategory c)
    {
        var p = new StackPanel { Spacing = 6, Margin = new Thickness(52, 0, 0, 0) };
        p.Children.Add(ATb(c.Why, "MiCaption"));
        if (c.State != ScanState.Ready && c.Id != AndroidCat.Accounts && c.Id != AndroidCat.Apps) p.Children.Add(ATb("Status: " + AndroidPlanner.Why(c), "MiCaption", 0.9));
        if (c.Id == AndroidCat.Accounts) foreach (var a in aScan.Accounts) p.Children.Add(ATb($"{a.Provider}  {a.Id}  •  {a.StatusLabel}", "MiCaption"));
        if (c.Id == AndroidCat.Apps) p.Children.Add(ATb($"{aScan.Apps.Count} app(s) detected. The next steps show which have a Windows version.", "MiCaption"));
        foreach (var it in c.Items.Take(100))
        {
            var item = it; var cb = new CheckBox { Content = $"{item.Name}  ({Fmt(item.Size)})", IsChecked = item.Selected, MinWidth = 0 };
            cb.Click += (_, _) => { item.Selected = cb.IsChecked == true; aPreset = Preset.Custom; RenderAndroid(); };
            p.Children.Add(cb);
        }
        if (c.Items.Count > 100) p.Children.Add(ATb($"Showing the first 100 of {c.Items.Count} items.", "MiCaption"));
        if (c.Items.Count > 0 && c.Items.Count < c.Count) p.Children.Add(ATb("Only a preview was sent by the phone. Single items cannot be unticked, only the whole category.", "MiCaption", 0.8));
        return p;
    }

    // 3) "Select data to transfer": same look as the phone app had it: logo, three radio rows separated by hairlines, "See what can't be transferred"
    void RenderMode(PlanSummary cur)
    {
        var accent = (Brush)Application.Current.Resources["TileBlue"];
        var page = new StackPanel { Spacing = 0, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Center };
        page.Children.Add(new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/logo.png")), Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });
        page.Children.Add(Centered("Choose what to move to your laptop.", "MiBody"));
        Border Hair() => new Border { Height = 1, Background = new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = 0.35 } };
        page.Children.Add(new Border { Height = 14 }); page.Children.Add(Hair());
        void Opt(Preset pr, string title, string desc)
        {
            bool on = aPreset == pr;
            var saved = aScan.Cats.Select(c => c.Selected).ToArray();
            if (pr != Preset.Custom) AndroidPlanner.Apply(aScan, pr, false);
            var s = AndroidPlanner.Summarize(aScan);
            if (pr != Preset.Custom) { for (int i = 0; i < saved.Length; i++) aScan.Cats[i].Selected = saved[i]; }   // preview only
            string line = pr == Preset.Custom ? (aPreset == Preset.Custom ? $"{cur.CategoryCount} categories  •  {Fmt(cur.Bytes)}" : "Choose items yourself")
                : s.CategoryCount == 0 ? "Nothing from this group is available on this phone." : $"{s.CategoryCount} categories  •  {Fmt(s.Bytes)}  •  about {AndroidPlanner.Eta(s.Eta)}";
            var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            var tt = ATb(title, "MiHeading", 1, false); if (on) tt.Foreground = accent; texts.Children.Add(tt);
            texts.Children.Add(ATb(line + (desc == "" ? "" : "\n" + desc), "MiCaption", 0.85));
            var dot = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
            dot.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 24, Height = 24, StrokeThickness = 2, Stroke = on ? accent : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 159, 176, 199)) });
            if (on) dot.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 12, Height = 12, Fill = accent });
            var g = new Grid { ColumnSpacing = 14, Padding = new Thickness(4, 16, 4, 16) };
            g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            g.Children.Add(texts); Grid.SetColumn(dot, 1); g.Children.Add(dot);
            var btn = new Button { Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0), CornerRadius = new CornerRadius(0) };
            btn.Click += (_, _) => { aPreset = pr; if (pr == Preset.Custom) aStep = AStep.Select; else AndroidPlanner.Apply(aScan, pr); RenderAndroid(); };
            AName(btn, title); page.Children.Add(btn); page.Children.Add(Hair());
        }
        Opt(Preset.Everything, "Everything", "");
        Opt(Preset.Essential, "Just accounts and contacts", "Calls and messages cannot be moved.");
        Opt(Preset.Custom, "Custom", "");
        if (aScan.Cats.Any(c => c.State == ScanState.PermissionDenied))
            page.Children.Add(new TextBlock { Text = "Some access is off on the phone. Open the MOVE IT app settings on the phone to allow it, then scan again.", Style = Sty("MiCaption"), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 245, 158, 11)), Margin = new Thickness(0, 16, 0, 0), TextAlignment = TextAlignment.Center });
        var why = new HyperlinkButton { Content = "See what can't be transferred", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 4) };
        why.Click += async (_, _) => await Msg("Cannot be transferred", "Passwords and sign-ins, SMS and call history, app data and app files, phone settings, home screen layout. Documents are not supported yet.");
        page.Children.Add(why);
        AndroidBody.Children.Add(page);
    }

    // 4) apps
    void RenderApps()
    {
        AndroidBody.Children.Add(ATb("MOVE IT cannot install Android apps on Windows. It only looks for official Windows versions (winget and Microsoft Store). Only exact name matches are found, so some apps show as not found even if a similar Windows app exists.", "MiCaption"));
        if (aChecking) AndroidBody.Children.Add(ATb($"Checking {aAppProg.Done}/{aAppProg.Total}  {aAppProg.Name}", "MiCaption"));
        foreach (var a in aScan.Apps)
        {
            var app = a; var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var cb = new CheckBox { IsChecked = app.Selected, IsEnabled = app.Installable && !app.AlreadyHere, MinWidth = 0 };
            cb.Click += (_, _) => app.Selected = cb.IsChecked == true; AName(cb, $"Install {app.Name}");
            g.Children.Add(cb);
            var t = new StackPanel(); t.Children.Add(ATb(app.Name + (app.Version != "" ? "  " + app.Version : ""), "MiSubhead"));
            t.Children.Add(ATb(app.AlreadyHere ? "Already installed on this PC" : app.WinLabel + (app.Installable ? $"  •  {app.WinSource}" : ""), "MiCaption"));
            Grid.SetColumn(t, 1); g.Children.Add(t); AndroidBody.Children.Add(ACard(g, 12));
        }
        if (aScan.Apps.Count == 0) AndroidBody.Children.Add(ATb("The phone did not report any apps.", "MiCaption"));
    }

    // 5) accounts
    void RenderAccounts()
    {
        AndroidBody.Children.Add(ATb("MOVE IT never sees or moves passwords, tokens or cookies. You sign in yourself on the official page.", "MiCaption"));
        foreach (var a in aScan.Accounts)
        {
            var acc = a; var p = new StackPanel { Spacing = 6 };
            p.Children.Add(ATb(acc.Provider, "MiSubhead")); if (acc.Id != "") p.Children.Add(ATb(acc.Id, "MiCaption"));
            p.Children.Add(ATb(acc.StatusLabel, "MiBody", 0.9));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (acc.Url != "") row.Children.Add(ABtn(acc.Url.StartsWith("ms-settings") ? "Open Windows Account Settings" : "Open Official Sign-in", () => _ = AccountSetup.OpenAsync(acc)));
            row.Children.Add(ABtn(acc.UserMarkedDone ? "Undo" : "Mark as Completed", () => { acc.UserMarkedDone = !acc.UserMarkedDone; RenderAndroid(); }));
            p.Children.Add(row); AndroidBody.Children.Add(ACard(p));
        }
        if (aScan.Accounts.Count == 0) AndroidBody.Children.Add(ATb("No accounts were reported by the phone.", "MiCaption"));
    }

    // 6) review
    void RenderReview(PlanSummary sum)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(ATb($"From: {aScan.DeviceName}", "MiBody")); p.Children.Add(ATb($"To: {DeviceName} (this PC)  →  {Path.Combine(dest, "Android-Migration")}", "MiBody"));
        p.Children.Add(ATb($"Total: {sum.FileCount} files, {Fmt(sum.Bytes)}  •  about {AndroidPlanner.Eta(sum.Eta)}", "MiSubhead"));
        AndroidBody.Children.Add(ACard(p));
        var cats = new StackPanel { Spacing = 4 }; cats.Children.Add(ATb("Selected categories", "MiSubhead"));
        foreach (var c in aScan.Cats.Where(c => c.Selected)) cats.Children.Add(ATb($"• {c.Title}" + (Capabilities.SendsFiles(c.Id) && c.Transferable ? $"  –  {c.SelCount} items, {Fmt(c.SelBytes)}" : "  –  guidance only"), "MiBody"));
        if (!aScan.Cats.Any(c => c.Selected)) cats.Children.Add(ATb("None", "MiBody", 0.7));
        AndroidBody.Children.Add(ACard(cats));
        var ap = aScan.Apps.Where(a => a.Result != AppResult.None).ToList();
        if (ap.Count > 0) { var s = new StackPanel { Spacing = 4 }; s.Children.Add(ATb("Applications", "MiSubhead")); foreach (var a in ap) s.Children.Add(ATb($"• {a.Name}: {AppResultText(a)}", "MiBody")); AndroidBody.Children.Add(ACard(s)); }
        var ac = aScan.Cat(AndroidCat.Accounts).Selected ? aScan.Accounts : new();
        if (ac.Count > 0) { var s = new StackPanel { Spacing = 4 }; s.Children.Add(ATb("Account setup (you sign in yourself)", "MiSubhead")); foreach (var a in ac) s.Children.Add(ATb($"• {a.Provider} {a.Id}: {a.StatusLabel}", "MiBody")); AndroidBody.Children.Add(ACard(s)); }
        if (sum.Excluded.Count > 0) { var s = new StackPanel { Spacing = 4 }; s.Children.Add(ATb("Not transferred", "MiSubhead")); foreach (var x in sum.Excluded) s.Children.Add(ATb("• " + x, "MiCaption")); AndroidBody.Children.Add(ACard(s)); }
        foreach (var w in sum.Warnings) AndroidBody.Children.Add(ATb("⚠ " + w, "MiCaption", 0.9));
        if (sum.Bytes > (2L << 30) && !aCable) AndroidBody.Children.Add(ATb("Tip: this is a big transfer. A USB cable with USB tethering is usually many times faster than Wi-Fi. Go back to the Wireless / Cable choice to use it.", "MiCaption", 0.9));
        AndroidBody.Children.Add(ATb("Permissions: the phone asks you for each one when it is needed. Denied permissions only skip that category.", "MiCaption", 0.8));
    }

    static string AppResultText(AndroidApp a) => a.Result switch
    {
        AppResult.Installed => "Successfully installed", AppResult.AlreadyInstalled => "Already installed", AppResult.Skipped => "Installation skipped",
        AppResult.ManualRequired => "Manual installation required", AppResult.NoVersion => "No compatible Windows version found", AppResult.Failed => "Installation failed" + (a.ResultNote != "" ? " (" + a.ResultNote + ")" : ""), _ => "–"
    };

    // 7) progress
    void RenderProgressView()
    {
        var page = new StackPanel { Spacing = 14, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Center };
        page.Children.Add(new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/logo.png")), Width = 52, Height = 52, HorizontalAlignment = HorizontalAlignment.Center });
        // big ring with the percent in the middle
        var ring = new Grid { Width = 190, Height = 190, HorizontalAlignment = HorizontalAlignment.Center };
        ring.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 170, Height = 170, StrokeThickness = 8, Stroke = new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = 0.25 } });
        aBar = new ProgressRing { IsIndeterminate = false, Minimum = 0, Maximum = 100, Value = 0, Width = 190, Height = 190, Foreground = (Brush)Application.Current.Resources["TileBlue"] };
        ring.Children.Add(aBar);
        aT1 = ATb("0%", "MiTitle", 1, false); aT1.HorizontalAlignment = HorizontalAlignment.Center; aT1.VerticalAlignment = VerticalAlignment.Center; aT1.FontSize = 38;
        ring.Children.Add(aT1);
        page.Children.Add(ring);
        aT2 = Centered("Waiting for the phone…", "MiBody"); aT3 = Centered("", "MiCaption");
        page.Children.Add(aT2); page.Children.Add(aT3);
        // one row per category, each with its own bar (photos, videos, audio, contacts)
        aCatRows.Clear();
        var list = new StackPanel { Spacing = 0 };
        var cats = aScan.Cats.Where(c => c.Selected && Capabilities.SendsFiles(c.Id) && c.Transferable).ToList();
        for (int i = 0; i < cats.Count; i++)
        {
            var c = cats[i]; int total = Math.Max(1, c.SelCount);
            var g = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 12, 0, 12) };
            g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var tile = ATile(c.Glyph, TileKey(c.Key), 38); g.Children.Add(tile);
            var mid = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(ATb(c.Title, "MiSubhead"));
            var bar = new ProgressBar { Minimum = 0, Maximum = total, Value = 0, Foreground = (Brush)Application.Current.Resources[TileKey(c.Key)] };
            mid.Children.Add(bar); Grid.SetColumn(mid, 1); g.Children.Add(mid);
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var cnt = ATb($"0 / {total}", "MiCaption", 0.85, false);
            var tick = new FontIcon { Glyph = "\uE73E", FontSize = 14, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 34, 197, 94)), Visibility = Visibility.Collapsed };
            right.Children.Add(tick); right.Children.Add(cnt); Grid.SetColumn(right, 2); g.Children.Add(right);
            list.Children.Add(g);
            if (i < cats.Count - 1) list.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = 0.3 } });
            aCatRows[c.Key] = (bar, cnt, tick, total);
        }
        if (cats.Count > 0) page.Children.Add(ACard(list, 16));
        page.Children.Add(Centered("Pause is not offered: the transfer cannot be paused safely in the middle of a file. You can cancel; finished files are kept.", "MiCaption"));
        AndroidBody.Children.Add(page); AndroidTick(null, null!);
    }

    // 8) summary (honest: never "success" when something failed or was skipped)
    void RenderSummary()
    {
        var st = web?.CatStats() ?? new(); long bytes = st.Values.Sum(v => v.Bytes); int ok = st.Values.Sum(v => v.Ok), bad = st.Values.Sum(v => v.Failed);
        var done = new List<string>(); var part = new List<string>(); var none = new List<string>();
        var rows = new List<(AndroidCategory Cat, string Right, bool Good)>();
        foreach (var c in aScan.Cats.Where(c => c.Selected && Capabilities.SendsFiles(c.Id) && c.Transferable))
        {
            st.TryGetValue(c.Key, out var v);
            if (v.Ok >= c.SelCount && v.Failed == 0) { done.Add(c.Title); rows.Add((c, $"{v.Ok} files  •  {Fmt(v.Bytes)}", true)); }
            else if (v.Ok > 0) { part.Add($"{c.Title} ({v.Ok}/{c.SelCount})"); rows.Add((c, $"{v.Ok} of {c.SelCount} files", false)); }
            else { none.Add(c.Title); rows.Add((c, "Nothing arrived", false)); }
        }
        bool clean = !aCancelled && part.Count == 0 && none.Count == 0 && bad == 0 && aEndMsg != "" && !aEndMsg.Contains("fail", StringComparison.OrdinalIgnoreCase) && !aEndMsg.Contains("disconnect", StringComparison.OrdinalIgnoreCase);
        var page = new StackPanel { Spacing = 14, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Center };
        // big badge: green tick (all good), amber cross (cancelled) or red warning (problems)
        var col = clean ? Windows.UI.Color.FromArgb(255, 34, 197, 94) : aCancelled ? Windows.UI.Color.FromArgb(255, 245, 158, 11) : Windows.UI.Color.FromArgb(255, 239, 68, 68);
        var badge = new Grid { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        badge.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 96, Height = 96, Fill = new SolidColorBrush(col) });
        badge.Children.Add(new FontIcon { Glyph = clean ? "\uE73E" : aCancelled ? "\uE711" : "\uE7BA", FontSize = 44, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
        page.Children.Add(badge);
        page.Children.Add(Centered(clean ? "All selected files were received." : aCancelled ? "The migration was cancelled. Files that arrived are kept." : "The migration finished with problems. See the lists below.", "MiHeading"));
        if (aEndMsg != "") page.Children.Add(Centered(aEndMsg, "MiCaption"));
        // three numbers
        var nums = new Grid { ColumnSpacing = 10 };
        for (int i = 0; i < 3; i++) nums.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        void Num(int col2, string big, string small) { var sp = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center }; sp.Children.Add(new TextBlock { Text = big, FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }); sp.Children.Add(Centered(small, "MiCaption")); var card = ACard(sp, 14); Grid.SetColumn(card, col2); nums.Children.Add(card); }
        Num(0, ok.ToString(), "files received"); Num(1, Fmt(bytes), "saved"); Num(2, bad.ToString(), "failed");
        page.Children.Add(nums);
        // what was moved, one row per category
        if (rows.Count > 0)
        {
            var list = new StackPanel { Spacing = 0 };
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var g = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 10, 0, 10) };
                g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                g.Children.Add(ATile(r.Cat.Glyph, TileKey(r.Cat.Key), 36));
                var t = ATb(r.Cat.Title, "MiSubhead"); t.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(t, 1); g.Children.Add(t);
                var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                right.Children.Add(ATb(r.Right, "MiCaption", 0.9, false));
                right.Children.Add(new FontIcon { Glyph = r.Good ? "\uE73E" : "\uE7BA", FontSize = 14, Foreground = new SolidColorBrush(r.Good ? Windows.UI.Color.FromArgb(255, 34, 197, 94) : Windows.UI.Color.FromArgb(255, 245, 158, 11)) });
                Grid.SetColumn(right, 2); g.Children.Add(right);
                list.Children.Add(g);
                if (i < rows.Count - 1) list.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = 0.3 } });
            }
            page.Children.Add(ACard(list, 16));
        }
        // long lists stay closed until the person opens them
        void Fold(string title, List<string> l)
        {
            if (l.Count == 0) return;
            var s2 = new StackPanel { Spacing = 3 }; foreach (var x in l) s2.Children.Add(ATb("• " + x, "MiBody"));
            page.Children.Add(new Expander { Header = $"{title} ({l.Count})", Content = s2, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        Fold("Applications", aScan.Apps.Where(a => a.Result != AppResult.None).Select(a => $"{a.Name}: {AppResultText(a)}").ToList());
        Fold("Accounts that still need sign-in", aScan.Accounts.Where(a => !a.UserMarkedDone).Select(a => $"{a.Provider} {a.Id}").ToList());
        Fold("Not supported / not sent", AndroidPlanner.Summarize(aScan).Excluded);
        // speed details, including the phone's link test
        var spd = web?.PhoneSpeed ?? "";
        if (spd != "") page.Children.Add(new Expander { Header = "Speed details (link test)", Content = ATb(spd, "MiCaption"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        var act = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        act.Children.Add(ABtn("Open Destination Folder", () => { try { Process.Start(new ProcessStartInfo("explorer.exe", Path.Combine(dest, "Android-Migration")) { UseShellExecute = true }); } catch { } }));
        if (aScan.Accounts.Count > 0) act.Children.Add(ABtn("Complete Account Setup", () => { aStep = AStep.Accounts; RenderAndroid(); }));
        if (aScan.Apps.Count > 0) act.Children.Add(ABtn("Review Applications", () => { aStep = AStep.Apps; RenderAndroid(); }));
        page.Children.Add(act);
        AndroidBody.Children.Add(page);
    }
}
