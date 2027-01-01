using System.Collections.ObjectModel;
using System.Security.Cryptography;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;
using QRCoder;
using WinRT.Interop;

namespace MoveIt;

public sealed partial class MainWindow : Window
{
    readonly ObservableCollection<SendItem> items = new();
    readonly ObservableCollection<DeviceItem> devices = new();
    readonly Dictionary<string, int> misses = new();
    string dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "MoveIt_Received");
    string targetIp = "", targetCode = "", targetName = "";
    WebShare? web; Receiver? rx; CancellationTokenSource? scanCts, txCts;
    int scanRounds;
    readonly DispatcherQueueTimer rxTimer, rxPanelTimer, rxPollTimer;
    bool rxHover, rxPanelOk;   // rxHover: pointer over icon/panel; rxPanelOk: details exist (a transfer started or ended), so hover may show them

    public MainWindow()
    {
        InitializeComponent();
        AndroidScroll.SizeChanged += (_, _) => FitBody(AndroidScroll, AndroidBody);
        ToolScroll.SizeChanged += (_, _) => FitBody(ToolScroll, ToolBody);
        AnchorOrb(SendParticle, SendStageFull, SendStage);   // the orb sits in the middle of the 280 px spacer, the line and the text are right below it
        Title = "MoveIt";
        BuildLinkPage(); BuildSharePage(); BuildExplorerPanel(); BuildNearbyPage(); BuildSendReceiveFlow();
        // real lists scroll inside their own card, so the page itself does not grow (Phase 5)
        FitLayout.FollowHeight(HistoryPage, 150, 200, h => HistList.MaxHeight = h);
        FitLayout.FollowHeight(SoftwarePage, 380, 180, h => SwList.MaxHeight = h);
        Fx.Fade(RxBottom, 0.35);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1000, 800));
        (AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter)?.Maximize();   // always open maximized
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "logo.ico")); } catch { }
        DeviceGrid.ItemsSource = devices;
        ItemList.ItemsSource = items;
        items.CollectionChanged += (_, _) => RefreshItemsUi();
        AboutVersion.Text = "Version " + AppInfo.Version;
        AboutEdition.Text = "Move your files, apps and settings to a new PC or phone.";   // one product: the same text in every edition
        InitSchedule();
        rxTimer = DispatcherQueue.CreateTimer(); rxTimer.Interval = TimeSpan.FromMilliseconds(120); rxTimer.Tick += (_, _) => RxTick();
        rxPanelTimer = DispatcherQueue.CreateTimer(); rxPanelTimer.Interval = TimeSpan.FromSeconds(4);
        rxPanelTimer.Tick += (_, _) => rxPanelTimer.Stop();   // transfer details stay visible: they are never auto-hidden
        Particle.IconHover += inside => { rxHover = inside; if (inside) { rxPanelTimer.Stop(); if (rxPanelOk) ShowRxPanel(true); } };
        Particle.IconTapped += () => { if (rxPanelOk && (rxConnected || rxReceiving)) ShowRxPanel(true); };   // the details stay on screen (never hidden by a tap)
        rxPollTimer = DispatcherQueue.CreateTimer(); rxPollTimer.Interval = TimeSpan.FromMilliseconds(500); rxPollTimer.Tick += (_, _) => RxPoll();
        Closed += (_, _) =>
        {
            ShareStop(); tray?.Dispose(); StopAll(true);
            // nothing may keep running after the window is really closed (hiding to the tray does not come here): timers, the update scheduler, the nearby beacon and the memory trim
            try { autoTimer?.Stop(); autoCts?.Cancel(); scheduleTimer?.Stop(); rxPollTimer.Stop(); Nearby.Stop(); Lean.Cancel(); } catch { }
        };
        AppWindow.Closing += AppWindow_Closing;
        // Lean runs on a timer thread, but the screen state may only be read on the UI thread: ask it there and wait (at most 2 s)
        Lean.Busy = () => { bool busyNow = true; using var got = new ManualResetEventSlim(); if (!DispatcherQueue.TryEnqueue(() => { try { busyNow = rxReceiving || Sending; } finally { got.Set(); } })) return true; got.Wait(2000); return busyNow; };
        Activated += (_, a) =>
        {
            bool away = a.WindowActivationState == WindowActivationState.Deactivated;
            Aurora.SetPaused(away); Particle.SetPaused(away); SendParticle.SetPaused(away);   // nothing animates while the window is in the background or minimised
            if (away) Lean.Schedule(); else Lean.Cancel();   // after a few seconds in the background the memory is given back to Windows
        };
        LoadSettings();
        HookAskUpdates();
        Net.PlainWarning = host =>
        {
            var tcs = new TaskCompletionSource<bool>();
            if (!DispatcherQueue.TryEnqueue(async () =>
            {
                try { tcs.TrySetResult(await Confirm("This connection is not encrypted", "The other laptop runs an older Move It that cannot encrypt. Your files and the pairing code would travel as plain data on this network. Continue only on a network you trust, or update Move It on the other laptop.", "Send anyway", "Cancel")); }
                catch { tcs.TrySetResult(false); }
            })) tcs.TrySetResult(false);
            return tcs.Task;
        };
        tray = new TrayIcon(WindowNative.GetWindowHandle(this), Path.Combine(AppContext.BaseDirectory, "Assets", "logo.ico"),
            TrayStatus, ShowFromTray, () => { ShowFromTray(); RefreshSettingsUi(); ShowPage(SettingsPage); }, () => { ShowFromTray(); exitRequested = true; Close(); });
        tray.IsSharing = () => lshare != null && !lshare.Stopped && !lshare.IsExpired;
        tray.StopShare = () => ShareClose("Sharing stopped from the tray menu. The link no longer works.");
        if (cfg.TrayEnabled) tray.Show();
        RootGrid.ActualThemeChanged += (_, _) => UpdateCaptionButtons();
        RootGrid.Loaded += (_, _) =>
        {
            UpdateCaptionButtons();
            StartAutoScheduler();
            RefreshTrustedUi();
            _ = WhatsNewOnStart();
            try { Nearby.Wake = kind => DispatcherQueue.TryEnqueue(() => WakeFor(kind)); Nearby.Start(() => DeviceName); } catch { }
            foreach (var pg in new Panel[] { HomePage, TxChoosePage, RxChoosePage, ScanPage, RxAndroidPage, SendPage, HistoryPage, SendIntentPage, SendPickPage, RxRadarPage, LinkPage, RxPage, SoftwarePage, MigrationPage }) { try { FitLayout.ShrinkPage(pg); } catch { } }
            try { FitLayout.ShrinkPage(SetupInner, 0.6); } catch { }
            foreach (UIElement el in new UIElement[] { SetupPage, HomePage, ScanPage, SendPage, TxChoosePage, RxChoosePage, RxAndroidPage, RxPage, HistoryPage, SettingsPage, MigrationPage, SoftwarePage, AndroidPage, ToolPage }) Fx.Fade(el);
        };
        _ = Task.Run(RecoverIncoming);   // reads the disk (partial files, leftover folders): not on the UI thread, a slow hard disk must not delay the first screen
        ExtendsContentIntoTitleBar = true; SetTitleBar(HeaderBar);
        if (!System.IO.File.Exists(NoGlassFlag)) SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();   // (Settings > Appearance > Liquid glass can turn it off) real blur behind the translucent surfaces; Windows shows a solid colour if transparency is off
        AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        UpdateCaptionButtons();
        ModeRadio.SelectedIndex = 1;
        if (!cfg.SetupDone) { SetupName.Text = cfg.DeviceName; SetupName.PlaceholderText = Environment.MachineName; }
        if (!cfg.SetupDone) BuildSetup();   // the first-run intro is shown only once: later starts do not build its rows and gradient tiles
        RefreshItemsUi();
        ShowPage(cfg.SetupDone ? HomePage : SetupPage);
    }

    // ---------- helpers ----------
    Grid? current, previous;

    void Drift(CompositeTransform t, double dx, double dy, double secs)
    {
        var sb = new Storyboard();
        foreach (var (p, v) in new[] { ("TranslateX", dx), ("TranslateY", dy) })
        {
            var an = new DoubleAnimation { From = 0, To = v, Duration = TimeSpan.FromSeconds(secs), AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Storyboard.SetTarget(an, t); Storyboard.SetTargetProperty(an, p); sb.Children.Add(an);
        }
        sb.Begin();
    }

    void ShowPage(Grid page)
    {
        if (page != RxPage) CloseAllowWait();
        // Settings / History are side pages: remember the real page we came from, not each other
        if (current != null && current != page && current != SettingsPage && current != HistoryPage && current != SoftwarePage && current != ToolPage) previous = current;
        if (current == SettingsPage && page != SettingsPage) LeaveSettingsSearch();   // pages are collapsed, not unloaded, so Unloaded never fires: unhook the search copies here
        current = page;
        foreach (var g in new[] { SetupPage, HomePage, ScanPage, SendPage, TxChoosePage, RxChoosePage, RxAndroidPage, RxPage, HistoryPage, SettingsPage, MigrationPage, SoftwarePage, AndroidPage, LinkPage, SharePage, ExplorerPage, NearbyPage, SendIntentPage, SendPickPage, RxRadarPage, ToolPage })
        {
            if (g == page) { g.Opacity = 0; g.Visibility = Visibility.Visible; DispatcherQueue.TryEnqueue(() => { g.Opacity = 1; Fx.Pop(g); }); }
            else g.Visibility = Visibility.Collapsed;
        }
        BackBtn.Visibility = page == HomePage || page == SetupPage ? Visibility.Collapsed : Visibility.Visible;
        SettingsBtn.Visibility = page == SettingsPage || page == SetupPage ? Visibility.Collapsed : Visibility.Visible;
        HistoryBtn.Visibility = page == HistoryPage || page == SetupPage ? Visibility.Collapsed : Visibility.Visible;
        UpdateHeaderStage();
        if (page == HomePage) { RxCancelLink(); ResetLink(); exReturn = false; sendFlow = migrationIntent = rxFlow = false; RxSessionCancel(); }   // the Wireless / Cable choice is asked again next time
        if (page == TxChoosePage) { exReturn = false; sendFlow = false; }
        if (page == RxChoosePage) rxFlow = false;
        if (page == SendPickPage) RenderSendPick();
        if (page == SendIntentPage) RefreshSendIntentStatus();
        if (page == RxRadarPage) StartRxRadar(); else StopRxRadar();
        if (page == ExplorerPage) RenderExplorerPanel();
        if (page == NearbyPage) StartNearby(); else StopNearby();
    }

    // while the full-screen particle stage is open it also runs under the header (no seam): header + caption buttons turn light
    bool stageLive;
    void UpdateHeaderStage()
    {
        bool live = (RxPage.Visibility == Visibility.Visible && RxLiveView.Visibility == Visibility.Visible)
            || (SendPage.Visibility == Visibility.Visible && SendStageFull.Visibility == Visibility.Visible)
            || (ToolPage.Visibility == Visibility.Visible && ToolStage.Visibility == Visibility.Visible);
        if (live == stageLive) return;
        stageLive = live;
        HeaderBar.RequestedTheme = live ? ElementTheme.Dark : ElementTheme.Default;
        UpdateCaptionButtons();
    }

    bool dialogOpen;
    async Task<bool> Confirm(string title, string text, string yes, string no)
    {
        if (dialogOpen) return false;
        dialogOpen = true;
        try
        {
            var r = await new MiDialog
            {
                Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = yes, CloseButtonText = no, DefaultButton = ContentDialogButton.Close,
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
            return r == ContentDialogResult.Primary;
        }
        finally { dialogOpen = false; }
    }

    async Task Msg(string title, string text)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        try { await new MiDialog { Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, CloseButtonText = "OK", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync(); }
        finally { dialogOpen = false; }
    }

    bool Sending => SendingPanel.Visibility == Visibility.Visible && TxLive.Visibility == Visibility.Visible && txCts != null;

    // Closing the window EXITS MoveIt (no tray yet). If a transfer is running, ask first so it is never ended by accident.
    bool closeConfirmed, exitRequested;
    bool trayForShare;   // the tray icon was added only to keep a share link running while the window is closed

    // after the server is closed: if the window was hidden only because of the share, Move It has nothing left to do, so it ends (or shows itself if it is still busy)
    void AfterShareClosed()
    {
        if (!trayForShare) return;
        trayForShare = false;
        if (cfg.TrayEnabled) return;
        if (AppWindow.IsVisible) { tray?.Hide(); return; }
        if (rxReceiving || Sending || queueRunning || bgBusy) { tray?.Hide(); AppWindow.Show(); Activate(); return; }
        exitRequested = true; Close();
    }
    TrayIcon? tray;
    string TrayStatus() => rxReceiving ? "Receiving files…" : Sending || queueRunning ? "Sending files…" : lshare != null && !lshare.Stopped && !lshare.IsExpired ? "Sharing a link…" : "Idle - no transfer running";
    public bool StartHiddenOk => cfg.TrayEnabled && tray is { Visible: true };
    void ShowFromTray() { AppWindow.Show(); Activate(); }

    void Note_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.NoteShowFile = NoteFileSwitch.IsOn; cfg.NoteDone = NoteDoneSwitch.IsOn;
        Toasts.ShowFile = cfg.NoteShowFile; Toasts.DoneOn = cfg.NoteDone; SaveSettings();
    }

    void Tray_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.TrayEnabled = TraySwitch.IsOn; SaveSettings();
        if (cfg.TrayEnabled) tray?.Show(); else tray?.Hide();
    }

    async void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs e)
    {
        if (cfg.TrayEnabled && tray is { Visible: true } && !exitRequested && !closeConfirmed) { e.Cancel = true; AppWindow.Hide(); return; }   // hide to tray, transfers keep running
        // a share link is open: closing the window must NOT close the server. Move It hides in the tray (the icon is added now if the person turned the tray off)
        // and the server keeps running; "Stop sharing" in the tray menu or the notification closes it.
        if (!exitRequested && !closeConfirmed && lshare != null && !lshare.Stopped && !lshare.IsExpired)
        {
            if (tray is { Visible: false }) { tray.Show(); if (tray.Visible && !cfg.TrayEnabled) trayForShare = true; }
            if (tray is { Visible: true }) { e.Cancel = true; AppWindow.Hide(); return; }
        }
        // Folder Sync groups set to run by themselves: closing the window keeps Move It in the tray, so they keep working (Exit in the tray menu stops them)
        if (!exitRequested && !closeConfirmed && SyncGroupRunner.HasAutomaticGroups())
        {
            if (tray is { Visible: false }) tray.Show();
            if (tray is { Visible: true }) { e.Cancel = true; AppWindow.Hide(); Toasts.Notify("Move It is still running", "It keeps your folders in sync. Use Exit in the tray menu to stop it."); return; }
        }
        if (queueRunning) { e.Cancel = true; return; }   // close the queue window first (that cancels it)
        if (!closeConfirmed && bgBusy && !(rxReceiving || Sending))
        {
            e.Cancel = true;
            if (!await Confirm("Exit Move It?", "An update is still running in the background. If you exit now it will be stopped.", "Stop update and exit", "Keep updating")) return;
            StopBackground(); await Task.Delay(300);
            closeConfirmed = true; Close(); return;
        }
        if (closeConfirmed || !(rxReceiving || Sending)) return;
        e.Cancel = true;
        if (!await Confirm("Exit Move It?", "A transfer is in progress. If you exit now it will be cancelled.", "Cancel transfer and exit", "Keep transferring")) return;
        if (rxReceiving) { CancelRx(); await Task.Delay(450); }   // let the cancel message reach the other laptop
        txCts?.Cancel();
        closeConfirmed = true; Close();
    }

    // Back works from every page. If a transfer is running, ask first, tell the other device, then leave.
    async Task GoBackAsync()
    {
        if (current == SetupPage) return;
        if (current == AndroidPage) { await AndroidBack(); return; }
        if (current == ExplorerPage) { ShowPage(HomePage); return; }
        if (ExplorerBack()) return;
        if (current == NearbyPage) { ShowPage(nearbyFromPick ? SendPickPage : TxChoosePage); return; }   // from the file picker: the selection is still there
        if (current == SendPickPage) { ShowPage(SendIntentPage); return; }
        if (current == SendIntentPage) { sendFlow = false; ShowPage(HomePage); return; }
        if (current == RxRadarPage) { RxCancelLink(); ShowPage(HomePage); return; }
        if (current == ScanPage && sendFlow) { StopAll(); ResetLink(); ShowPage(SendIntentPage); return; }
        if (current == LinkPage) { LinkBack(); return; }
        if (current == SharePage) { await ShareBack(); return; }
        if (current == ToolPage) { CloseToolPage(); return; }
        if (current == SettingsPage || current == HistoryPage) { ShowPage(previous ?? HomePage); return; }
        if (current == SoftwarePage) { ShowPage(SettingsPage); return; }
        if (current == MigrationPage) { ShowPage(SendPage); return; }   // Migration Center opens from the Send page
        if (current == RxPage && rxReceiving)
        {
            if (!await Confirm("Cancel this transfer?", "A transfer is in progress. If you leave now it will be cancelled.", "Cancel transfer", "Keep receiving")) return;
            if (rxReceiving) { CancelRx(); await Task.Delay(450); } // give the cancel message time to reach the sender
        }
        else if (current == SendPage && Sending)
        {
            if (!await Confirm("Cancel this transfer?", "A transfer is in progress. If you leave now it will be cancelled.", "Cancel transfer", "Keep sending")) return;
            txCts?.Cancel(); await Task.Delay(450);
        }
        if (current == RxAndroidPage) { ShowPage(rxFlow ? RxRadarPage : RxChoosePage); return; }
        if (current == RxPage && rxEnded) { StopAll(); RxSessionCancel(); ShowPage(HomePage); return; }   // a cancelled / failed receive: Home
        if (current == RxPage && (rxFlow || cfg.MobileShare)) { StopAll(); RxSessionCancel(); ShowPage(rxFlow ? RxRadarPage : RxChoosePage); return; }
        StopAll(); ShowPage(HomePage);
    }
    async void Back_Accel(KeyboardAccelerator a, KeyboardAcceleratorInvokedEventArgs e)
    {
        // Esc / Alt+Left must not also fire when a dialog or dropdown is open (Esc is meant to close that first)
        if (current == HomePage || VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).Count > 0) return;
        e.Handled = true; await GoBackAsync();
    }
    // Narrow (< 760 px): smaller side padding and a single column of mode choices. Cards are single-column everywhere.
    bool? narrowLayout;
    void Root_SizeChanged(object s, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width);

    void ApplyLayout(double width)
    {
        bool n = width < 760;
        if (narrowLayout == n) return;
        narrowLayout = n;
        PagesHost.Padding = n ? new Thickness(14, 0, 14, 0) : new Thickness(24, 0, 24, 0);
        ModeRadio.MaxColumns = n ? 1 : 3;
        ApplySettingsLayout(n);
    }

    async void Root_PointerPressed(object s, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(RootGrid).Properties.IsXButton1Pressed) return;
        if (current != HomePage) await GoBackAsync();
    }
    async void Back_Click(object s, RoutedEventArgs e) => await GoBackAsync();

    void StopAll(bool sync = false)
    {
        rxGen++; rxTimer.Stop(); rxPanelTimer.Stop(); StopQrSpin(); rxReceiving = false; rxConnected = false;
        try { RxMultiReset(); } catch { }
        scanCts?.Cancel(); txCts?.Cancel();
        ScanRadar.Stop(); Particle.Stop(); SendParticle.Stop();
        StopRxTunnel(); rx?.Stop(); rx = null; web?.Stop(); web = null;
        LaptopDirect.Stop();
        // files that finished but were never moved out of the staging folder go to the default save folder
        var st = stage; stage = "";
        if (st != "")
        {
            var target = dest;
            void Work() { try { MoveStaged(st, target); Directory.Delete(st, true); } catch { } }
            if (sync) Work(); else _ = Task.Run(Work);
        }
    }

    T Init<T>(T picker) { InitializeWithWindow.Initialize(picker!, WindowNative.GetWindowHandle(this)); return picker; }
    static string Fmt(double n) => AppInfo.Fmt(n);

    // ---------- settings ----------
    AppSettings cfg = new();
    bool loadingSettings;
    static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "settings.json");
    string DeviceName => string.IsNullOrWhiteSpace(cfg.DeviceName) ? Environment.MachineName : cfg.DeviceName.Trim();

    void LoadSettings()
    {
        try { if (File.Exists(SettingsFile)) cfg = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(SettingsFile), AppJson.Default.AppSettingsInfo) ?? new(); }
        catch { cfg = new(); }
        if (cfg.WingetConsent || cfg.AutoAppsOn) StoreEdition.WingetConsented = true;   // an earlier "Continue", or the person had already switched on automatic app updates (both editions ask once)
        // settings saved by an earlier version have the old default (on): switch it off once, a later choice is kept
        if (cfg.UtilRev < 1) { cfg.ShowUtilities = false; cfg.UtilRev = 1; SaveSettings(); }   // "More" on the home page is off by default now
        if (cfg.BrandingRev < 1) { cfg.BrandingOn = cfg.ShareBrandOn && cfg.ReportBrandOn; cfg.BrandingRev = 1; SaveSettings(); }   // the two older branding switches became one
        if (cfg.SecurityRev < 1) { cfg.AllowPlain = false; cfg.SecurityRev = 1; SaveSettings(); }
        // the short link address is no longer a setting: every link uses LinkShare.DefaultWorker (an old saved value is ignored)
        cfg.WorkerUrl = LinkShare.DefaultWorker;
        if (cfg.SaveFolder != "") dest = cfg.SaveFolder;
        ApplyTheme(cfg.Theme);
        ApplyOled();
        RefreshSettingsUi();
    }

    void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, System.Text.Json.JsonSerializer.Serialize(cfg, AppJson.Default.AppSettingsInfo));
        }
        catch { }
    }

    void RefreshSettingsUi()
    {
        loadingSettings = true;
        ThemeRadio.SelectedIndex = cfg.Theme == "Light" ? 1 : cfg.Theme == "Dark" ? 2 : 0;
        NameBox.Text = cfg.DeviceName; NameBox.PlaceholderText = Environment.MachineName;
        StartupSwitch.IsOn = StartupReg.IsEnabled(); TraySwitch.IsOn = cfg.TrayEnabled;
        ShareBrandSwitch.IsOn = cfg.BrandingOn; LinkShare.Branding = cfg.BrandingOn;
        FolderText.Text = dest; OpenSwitch.IsOn = cfg.OpenWhenDone; MobileSwitch.IsOn = cfg.MobileShare; PlainSwitch.IsOn = cfg.AllowPlain; AutoResumeSwitch.IsOn = cfg.AutoResume; VirusCheckSwitch.IsOn = cfg.VirusCheck; MalwareGate.Enabled = cfg.VirusCheck; Net.AllowPlainFallback = cfg.AllowPlain;
        PerfCombo.SelectedIndex = Math.Clamp(cfg.PerfMode, 0, 3); Adaptive.Selected = (PerfProfile)PerfCombo.SelectedIndex;
        CompressCombo.SelectedIndex = Math.Clamp(cfg.CompressMode, 0, 4); CzPolicy.Mode = (CzMode)CompressCombo.SelectedIndex;
        JunkSkipSwitch.IsOn = cfg.SkipJunk; JunkRules.Skip = cfg.SkipJunk; NoteFileSwitch.IsOn = cfg.NoteShowFile; NoteDoneSwitch.IsOn = cfg.NoteDone; Toasts.ShowFile = cfg.NoteShowFile; Toasts.DoneOn = cfg.NoteDone;
        // a name the person chose replaces the generic "This laptop" label everywhere
        bool named = !string.IsNullOrWhiteSpace(cfg.DeviceName);
        string prefix = named ? "" : "This laptop: ";
        HomeInfo.Text = prefix + DeviceName;
        _ = Task.Run(() => Net.LocalIp()).ContinueWith(t => { if (t.IsCompletedSuccessfully) DispatcherQueue.TryEnqueue(() => HomeInfo.Text = prefix + $"{DeviceName}  •  {t.Result}"); }, TaskScheduler.Default);
        MigMineTitle.Text = named ? DeviceName : "This laptop";
        NameSaveBtn.IsEnabled = false;
        UtilSwitch.IsOn = cfg.ShowUtilities; UpdateUtilitiesHome();
        InfoModeBox.SelectedIndex = cfg.InfoAdvanced ? 1 : 0; ApplyInfoMode();
        RefreshAutoSummary();
        loadingSettings = false;
    }

    // Appearance: "Optimize for OLED" (pure black in dark mode) and "Liquid glass" (translucent cards + blur behind the window).
    // Both are remembered in small flag files. Glass OFF = solid surfaces and no blur, for people who find the effect distracting or slow.
    static string OledFlag => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt.oled");
    static string NoGlassFlag => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt.noglass");
    bool oledBoxAdded;
    // menus, flyouts and dialogs in dark mode: black tint in OLED mode (solid black without glass) instead of the grey #202226
    static void ApplyFlyoutBlack(bool oled, bool glass)
    {
        foreach (var dict in Application.Current.Resources.MergedDictionaries.Prepend(Application.Current.Resources))
        {
            if (dict is XamlControlsResources || !dict.ThemeDictionaries.TryGetValue("Default", out var o) || o is not ResourceDictionary d) continue;
            foreach (var key in new[] { "MenuFlyoutPresenterBackground", "FlyoutPresenterBackground", "ComboBoxDropDownBackground", "AutoSuggestBoxSuggestionsListBackground", "ContentDialogBackground", "ContentDialogTopOverlay" })
            {
                if (!d.TryGetValue(key, out var v) || v is not Microsoft.UI.Xaml.Media.AcrylicBrush a) continue;
                var tint = oled ? Windows.UI.Color.FromArgb(255, 5, 5, 7) : Windows.UI.Color.FromArgb(255, 0x20, 0x22, 0x26);
                a.TintColor = tint; a.FallbackColor = tint;
                a.TintOpacity = oled && !glass ? 1 : key == "ContentDialogTopOverlay" ? 0.35 : 0.62;
                a.TintLuminosityOpacity = oled && !glass ? 1 : 0.78;
            }
        }
    }

    void ApplyOled()
    {
        bool on = System.IO.File.Exists(OledFlag);
        bool glass = !System.IO.File.Exists(NoGlassFlag);
        var themes = Application.Current.Resources.ThemeDictionaries;
        void Set(string theme, string key, uint argb) => ((Microsoft.UI.Xaml.Media.SolidColorBrush)((ResourceDictionary)themes[theme])[key]).Color =
            Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        // OLED + glass: the window stays pure black (no backdrop behind it, see BgBrush alpha FF) while cards and flyouts keep a deep see-through tint and their rim.
        // OLED without glass: pure black cards too, hairline borders, no acrylic.
        Set("Default", "BgBrush", on ? 0xFF000000u : glass ? 0xC8101114u : 0xFF101114u);
        Set("Default", "GlassBrush", on ? (glass ? 0x7A121418u : 0xFF050507u) : glass ? 0x99262930u : 0xFF262930u);
        if (themes["Default"] is ResourceDictionary dk && dk["GlassRim"] is Microsoft.UI.Xaml.Media.LinearGradientBrush rim && rim.GradientStops.Count == 2)
        {   // without glass the rim becomes a flat 1 px hairline (#1F232B on OLED)
            rim.GradientStops[0].Color = glass ? Windows.UI.Color.FromArgb(0x40, 255, 255, 255) : on ? Windows.UI.Color.FromArgb(255, 0x1F, 0x23, 0x2B) : Windows.UI.Color.FromArgb(0x24, 255, 255, 255);
            rim.GradientStops[1].Color = glass ? Windows.UI.Color.FromArgb(0x12, 255, 255, 255) : on ? Windows.UI.Color.FromArgb(255, 0x1F, 0x23, 0x2B) : Windows.UI.Color.FromArgb(0x24, 255, 255, 255);
        }
        ApplyFlyoutBlack(on, glass);
        UpdateCaptionButtons();
        Set("Light", "BgBrush", glass ? 0xC8F3F5F9u : 0xFFF3F5F9u);
        Set("Light", "GlassBrush", glass ? 0xB3FFFFFFu : 0xFFFFFFFFu);
        try { SystemBackdrop = glass ? new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop() : null; } catch (Exception) { }
        if (oledBoxAdded) return;
        oledBoxAdded = true;
        var glassBox = new Microsoft.UI.Xaml.Controls.CheckBox { Content = "Liquid glass effect (translucent cards and blur)", IsChecked = glass };
        glassBox.Click += (_, _) =>
        {
            try { if (glassBox.IsChecked == true) System.IO.File.Delete(NoGlassFlag); else System.IO.File.WriteAllText(NoGlassFlag, "1"); }
            catch (Exception) { }
            ApplyOled();
        };
        SecAppearance.Children.Add(glassBox);
        var box = new Microsoft.UI.Xaml.Controls.CheckBox { Content = "Optimize for OLED (pure black in dark mode)", IsChecked = on };
        box.Click += (_, _) =>
        {
            try { if (box.IsChecked == true) System.IO.File.WriteAllText(OledFlag, "1"); else System.IO.File.Delete(OledFlag); }
            catch (Exception) { }
            ApplyOled();
        };
        SecAppearance.Children.Add(box);
    }

    void ApplyTheme(string t)
    {
        RootGrid.RequestedTheme = t == "Light" ? ElementTheme.Light : t == "Dark" ? ElementTheme.Dark : ElementTheme.Default;
        MiUi.Theme = RootGrid.RequestedTheme;
        UpdateCaptionButtons();
    }

    // The system minimize / maximize / close buttons follow the SYSTEM theme, not the app theme. If the app is dark
    // but Windows is light (or the other way round) they become invisible, so we colour them ourselves.
    void UpdateCaptionButtons()
    {
        try
        {
            bool appDark = RootGrid.ActualTheme == ElementTheme.Dark;
            Aurora.SetDark(appDark);
            bool dark = appDark || stageLive;   // the particle stage is always dark
            Windows.UI.Color Argb(byte a, byte r, byte g, byte b) => Windows.UI.Color.FromArgb(a, r, g, b);
            var fg = dark ? Argb(255, 255, 255, 255) : Argb(255, 20, 20, 20);
            var tb = AppWindow.TitleBar;
            tb.ButtonForegroundColor = fg; tb.ButtonHoverForegroundColor = fg; tb.ButtonPressedForegroundColor = fg;
            tb.ButtonInactiveForegroundColor = dark ? Argb(255, 150, 155, 170) : Argb(255, 110, 115, 130);
            tb.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            tb.ButtonHoverBackgroundColor = dark ? Argb(40, 255, 255, 255) : Argb(30, 0, 0, 0);
            tb.ButtonPressedBackgroundColor = dark ? Argb(70, 255, 255, 255) : Argb(55, 0, 0, 0);
        }
        catch { }
    }

    void OpenSettings_Click(object s, RoutedEventArgs e) { RefreshSettingsUi(); ShowPage(SettingsPage); }

    void Theme_Changed(object s, SelectionChangedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.Theme = ThemeRadio.SelectedIndex == 1 ? "Light" : ThemeRadio.SelectedIndex == 2 ? "Dark" : "Default";
        ApplyTheme(cfg.Theme); SaveSettings();
    }

    void Name_LostFocus(object s, RoutedEventArgs e) { if (NameBox.Text.Trim() != (cfg.DeviceName ?? "").Trim()) { cfg.DeviceName = NameBox.Text.Trim(); SaveSettings(); RefreshSettingsUi(); } }
    void Name_TextChanged(object s, TextChangedEventArgs e) { if (NameSaveBtn != null) NameSaveBtn.IsEnabled = NameBox.Text.Trim() != (cfg.DeviceName ?? "").Trim(); }
    async void NameSave_Click(object s, RoutedEventArgs e)
    {
        cfg.DeviceName = NameBox.Text.Trim(); SaveSettings(); RefreshSettingsUi();   // RefreshSettingsUi updates the home page and every other place that shows the name
        NameSaveBtn.Content = "Saved"; NameSaveBtn.IsEnabled = false;
        await Task.Delay(1500); NameSaveBtn.Content = "Save name";
    }

    async void SettingsFolder_Click(object s, RoutedEventArgs e)
    {
        var p = Init(new FolderPicker()); p.FileTypeFilter.Add("*");
        var f = await p.PickSingleFolderAsync();
        if (f != null) { dest = f.Path; cfg.SaveFolder = dest; SaveSettings(); RefreshSettingsUi(); }
    }

    void Open_Toggled(object s, RoutedEventArgs e) { if (loadingSettings) return; cfg.OpenWhenDone = OpenSwitch.IsOn; SaveSettings(); }
    // ---------- updates (safe workflow: user starts it, https only, SHA-256 checked, user confirms before the installer runs) ----------
    UpdateInfo? pendingUpdate;
    // About > "Check for updates": the only update control. It asks GitHub for the latest published release and, when a newer one exists,
    // offers to download it (https only, SHA-256 checked, you confirm before the installer runs). If no release is published, it says so.
    async void UpdateCheck_Click(object s, RoutedEventArgs e)
    {
        UpdateGetBtn.Visibility = Visibility.Collapsed; pendingUpdate = null;
        if (StoreEdition.IsStore)   // Phase 14: the Store updates the app; Move It only asks the Store and says what it answered. No installer is ever downloaded here
        {
            UpdateCheckBtn.IsEnabled = false; UpdateText.Text = "Asking the Microsoft Store…";
            try
            {
                var r = await StoreSelfUpdate.CheckAsync(WinRT.Interop.WindowNative.GetWindowHandle(this));
                UpdateText.Text = r.Text;
                if (r.State == StoreUpdateState.Available) { UpdateGetBtn.Content = "Update from Microsoft Store"; UpdateGetBtn.Visibility = Visibility.Visible; }
            }
            finally { UpdateCheckBtn.IsEnabled = true; }
            return;
        }
        UpdateCheckBtn.IsEnabled = false; UpdateText.Text = "Checking…";
        try
        {
            var u = await Updater.CheckAsync(Updater.LatestReleaseApi);
            if (u == null) UpdateText.Text = $"You have the latest version ({AppInfo.Version}).";
            else { pendingUpdate = u; UpdateText.Text = $"Version {u.Version} is available (you have {AppInfo.Version}).\n{u.Notes}"; UpdateGetBtn.Visibility = Visibility.Visible; }
        }
        catch (Exception ex) { UpdateText.Text = ex is InvalidOperationException ? Plain.Why(ex) : "Could not check for updates: " + Plain.Why(ex); }
        finally { UpdateCheckBtn.IsEnabled = true; }
    }

    async void UpdateGet_Click(object s, RoutedEventArgs e)
    {
        if (StoreEdition.IsStore) { await StoreUpdateInstall(); return; }
        var u = pendingUpdate; if (u == null || StoreEdition.IsStore) return;
        if (rxReceiving || Sending) { await Msg("Transfer in progress", "Finish or cancel the transfer before updating."); return; }
        if (!await Confirm("Install Move It " + u.Version + "?", "The installer will be downloaded and checked first. Move It closes while it updates. Your settings and history are kept.", "Download", "Not now")) return;
        UpdateGetBtn.IsEnabled = false; UpdateText.Text = "Downloading…";
        try
        {
            var path = await Updater.DownloadVerifiedAsync(u, new Progress<double>(p => UpdateText.Text = $"Downloading… {p:0}%"));
            UpdateText.Text = "Download verified (checksum matches).";
            if (!await Confirm("Run the installer now?", "The file was checked against the published checksum. Windows may still show its own security prompt.", "Install now", "Later")) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            closeConfirmed = true; Close();
        }
        catch (Exception ex) { UpdateText.Text = "Update failed: " + Plain.Why(ex); }
        finally { UpdateGetBtn.IsEnabled = true; }
    }

    // Store edition: the person pressed "Update from Microsoft Store". The Store downloads and installs; Windows may close Move It to finish.
    async Task StoreUpdateInstall()
    {
        if (rxReceiving || Sending) { await Msg("Transfer in progress", "Finish or cancel the transfer before updating."); return; }
        if (!await Confirm("Update Move It?", "The Microsoft Store will download and install the update. Move It may close and restart while Windows finishes it. Your settings and history are kept.", "Update", "Not now")) return;
        UpdateGetBtn.IsEnabled = false; UpdateText.Text = "Updating through the Microsoft Store…";
        try
        {
            var r = await StoreSelfUpdate.InstallAsync(WinRT.Interop.WindowNative.GetWindowHandle(this), new Progress<double>(p => UpdateText.Text = $"Updating through the Microsoft Store… {p:0}%"));
            UpdateText.Text = r.Text;
            if (r.State == StoreUpdateState.Done) UpdateGetBtn.Visibility = Visibility.Collapsed;
        }
        finally { UpdateGetBtn.IsEnabled = true; }
    }

    async void Startup_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        bool want = StartupSwitch.IsOn;
        if (StartupReg.Set(want)) return;
        // could not change it (policy / permissions / switched off in Windows): show the real state and say why, do not pretend
        loadingSettings = true; StartupSwitch.IsOn = StartupReg.IsEnabled(); loadingSettings = false;
        var st = StartupReg.State();
        if (st == StartupState.BlockedByUser && want)
        {
            // only Windows can undo a switch-off made in Settings; Move It opens that Settings page, the person flips the switch
            if (await Confirm("Startup setting", StartupReg.Explain(st), "Open Settings", "Not now")) { try { await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps")); } catch { } }
            return;
        }
        await Msg("Startup setting", StartupReg.Explain(st));
    }
    void Mobile_Toggled(object s, RoutedEventArgs e) { if (loadingSettings) return; cfg.MobileShare = MobileSwitch.IsOn; SaveSettings(); }

    void Reset_Click(object s, RoutedEventArgs e)
    {
        cfg = new();
        dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "MoveIt_Received");
        tray?.Hide(); SaveSettings(); ApplyTheme("Default"); RefreshSettingsUi();
    }

    // ---------- history ----------
    void OpenHistory_Click(object s, RoutedEventArgs e) { RefreshHistory(); ShowPage(HistoryPage); }

    void RefreshHistory()
    {
        var rows = HistoryStore.Load().Select(HistoryRow.From).ToList();
        HistList.ItemsSource = rows;
        HistEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        HistClearBtn.IsEnabled = rows.Count > 0;
    }

    async void HistClear_Click(object s, RoutedEventArgs e)
    {
        if (await Confirm("Clear history?", "This removes the list of past transfers. Your files are not touched.", "Clear", "Keep")) { HistoryStore.Clear(); RefreshHistory(); }
    }

    // ---------- home ----------
    void SendCard_Click(object s, RoutedEventArgs e) => OpenSendIntent();   // Complete Data Migration or Transfer Some Files (SendReceiveFlow.cs); the old device-type page is one link away
    void TxToLaptop_Click(object s, RoutedEventArgs e) => ChooseLink(LinkUse.Send, () => { ShowPage(ScanPage); StartScan(); });
    void TxToPhone_Click(object s, RoutedEventArgs e) => PhoneSend_Click(s, e);   // PC to Phone (PhoneSend.cs)
    void RxCard_Click(object s, RoutedEventArgs e) => OpenReceiveRadar();   // radar of nearby devices with the other ways below it (SendReceiveFlow.cs)
    void RxFromLaptop_Click(object s, RoutedEventArgs e) => ChooseLink(LinkUse.ReceiveLaptop, () => StartReceiving(false));
    void RxFromPhone_Click(object s, RoutedEventArgs e) => ChooseLink(LinkUse.ReceivePhone, () => OpenPhoneFind());   // "Android phone or tablet": this laptop looks for phones nearby (PhoneFindUi.cs)

    // ---------- scan ----------
    async void StartScan()
    {
        scanCts?.Cancel(); scanCts = new(); var ct = scanCts.Token;
        devices.Clear(); misses.Clear(); scanRounds = 0; ScanRadar.DeviceLabel = DeviceName; ScanRadar.Start();
        UpdateScanUi();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var found = await LinkScan();
                if (ct.IsCancellationRequested) break;
                scanRounds++;
                foreach (var (ip, name) in found)
                {
                    misses[ip] = 0;
                    if (!devices.Any(d => d.Ip == ip)) devices.Add(new DeviceItem(ip, name, ActiveLink(ip)));
                }
                foreach (var d in devices.ToList())   // drop devices that were not seen 3 searches in a row
                    if (!found.Any(f => f.Ip == d.Ip)) { misses[d.Ip] = misses.GetValueOrDefault(d.Ip) + 1; if (misses[d.Ip] >= 3) devices.Remove(d); }
                UpdateScanUi();
                await Task.Delay(1000, ct);
            }
            catch (OperationCanceledException) { break; }
            catch { scanRounds++; UpdateScanUi(); await Task.Delay(1500); }
        }
    }

    void UpdateScanUi()
    {
        bool any = devices.Count > 0;
        ScanTitle.Text = any ? $"{devices.Count} laptop{(devices.Count == 1 ? "" : "s")} found. Tap one" : scanRounds >= 3 ? "No laptops found yet" : "Looking for nearby laptops…";
        ScanLoading.Visibility = Visibility.Visible;
        ScanEmpty.Visibility = !any && scanRounds >= 3 ? Visibility.Visible : Visibility.Collapsed;
        DeviceGrid.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    void Device_Click(object s, ItemClickEventArgs e) { if (e.ClickedItem is DeviceItem d) ChooseTarget(d.Ip, d.Name); }

    async void Manual_Click(object s, RoutedEventArgs e)
    {
        var code = new TextBox { Header = "Pairing code (shown on the receiving laptop)", MaxLength = 6, PlaceholderText = "000000" };
        var ip = new TextBox { Header = "IP address (optional, leave empty to find automatically)", PlaceholderText = "e.g. 192.168.1.5" };
        var panel = new StackPanel { Spacing = 12 }; panel.Children.Add(code); panel.Children.Add(ip);
        var dlg = new MiDialog
        {
            Title = "Connect manually", Content = panel, PrimaryButtonText = "Connect", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary || code.Text.Trim() == "") return;
        string host = ip.Text.Trim(), name = host;
        if (host == "")
        {
            var found = await LinkScan();
            if (found.Count == 0) { await Msg("Not found", useCable ? "No laptop found on the cable. Type its IP address too." : "No laptop found on this WiFi. Type its IP address too."); return; }
            host = found[0].Ip; name = found[0].Name;
        }
        GoSend(host, name, code.Text.Trim());
    }

    async void ChooseTarget(string ip, string name)
    {
        var box = new TextBox { Header = "6-digit code shown on the receiving laptop", MaxLength = 6, PlaceholderText = "000000" };
        var dlg = new MiDialog
        {
            Title = $"Connect to {name}", Content = box, PrimaryButtonText = "Connect", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary || box.Text.Trim() == "") return;
        GoSend(ip, name, box.Text.Trim());
    }

    void GoSend(string ip, string name, string code)
    {
        if (!PrepareRoute(ip)) { _ = Msg("Not on the cable", "This address is not reachable over the cable connection. Check the cable and choose Cable on both laptops, or go back and choose Wireless."); return; }
        targetIp = ip; targetCode = code; targetName = name;
        scanCts?.Cancel(); ScanRadar.Stop();
        SendTitle.Text = $"Send to {name}";
        ResetSendView();
        ApplySendIntent();   // Complete Data Migration opens in migration mode, Transfer Some Files never does
        ShowPage(SendPage);
    }

    // ---------- send ----------
    void RefreshItemsUi()
    {
        ItemsEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ItemList.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        long total = items.Where(i => !i.Folder).Sum(i => i.Size);
        SendSummary.Text = items.Count == 0 ? "" : $"{items.Count} item{(items.Count == 1 ? "" : "s")}" + (total > 0 ? $"  •  {Fmt(total)}" : "");
    }

    static SendItem MakeItem(string path, bool folder)
    {
        long size = 0;
        if (!folder) { try { size = new FileInfo(path).Length; } catch { } }
        return new SendItem
        {
            FullPath = path, Folder = folder, Size = size,
            Name = Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path,
            Detail = folder ? "Folder  •  " + path : Fmt(size) + "  •  " + (Path.GetDirectoryName(path) ?? "")
        };
    }

    void AddItem(string path, bool folder) { if (!items.Any(i => i.FullPath == path)) items.Add(MakeItem(path, folder)); }

    async void AddFiles_Click(object s, RoutedEventArgs e)
    {
        var p = Init(new FileOpenPicker()); p.FileTypeFilter.Add("*");
        if (ModeRadio.SelectedIndex == 0)
        {
            var one = await p.PickSingleFileAsync();
            if (one != null) { items.Clear(); AddItem(one.Path, false); }
            return;
        }
        var fs = await p.PickMultipleFilesAsync();
        if (fs != null) foreach (var f in fs) AddItem(f.Path, false);
    }

    async void AddFolder_Click(object s, RoutedEventArgs e)
    {
        var p = Init(new FolderPicker()); p.FileTypeFilter.Add("*");
        var f = await p.PickSingleFolderAsync();
        if (f != null) AddItem(f.Path, true);
    }

    void RemoveItem_Click(object s, RoutedEventArgs e)
    {
        if (s is Button b && b.Tag is string path) { var it = items.FirstOrDefault(i => i.FullPath == path); if (it != null) items.Remove(it); }
    }

    void Clear_Click(object s, RoutedEventArgs e) => items.Clear();

    void Mode_Changed(object s, SelectionChangedEventArgs e)
    {
        int m = ModeRadio.SelectedIndex;
        FilesCard.Visibility = m == 2 ? Visibility.Collapsed : Visibility.Visible;
        if (m == 2) RefreshCategorySizes();
        MigCard.Visibility = m == 2 ? Visibility.Visible : Visibility.Collapsed;
        AddFolderBtn.Visibility = m == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (m == 0 && items.Count > 1) { var first = items[0]; items.Clear(); items.Add(first); }
    }

    void ClearAll_Click(object s, RoutedEventArgs e)
    {
        foreach (var c in new[] { CbDesktop, CbDocuments, CbDownloads, CbPictures, CbVideos, CbMusic, CbApps, CbBrowser, CbGames, CbDev, CbDesktopLook, CbBluetooth }) c.IsChecked = false;
    }

    void SelectAll_Click(object s, RoutedEventArgs e)
    {
        foreach (var c in new[] { CbDesktop, CbDocuments, CbDownloads, CbPictures, CbVideos, CbMusic, CbApps, CbBrowser, CbGames, CbDev, CbDesktopLook, CbBluetooth }) c.IsChecked = true;
    }

    void ResetSendView()
    {
        PickPanel.Visibility = Visibility.Visible; SendingPanel.Visibility = Visibility.Collapsed; SendStageFull.Visibility = Visibility.Collapsed; UpdateHeaderStage();
        TxResult.Visibility = Visibility.Collapsed; TxLive.Visibility = Visibility.Visible;
        TxSummary.Visibility = Visibility.Collapsed; TxMoreBtn.Visibility = Visibility.Collapsed; TxReportBtn.Visibility = Visibility.Collapsed;
        SendParticle.Stop(); txAnimating = false;
    }

    readonly RateMeter txRate = new(); long txTotal; int txFiles;
    long autoBase = -1;   // first byte count seen by an automatic resume; real progress after it gives the retry budget back
    long txStartMs, txEndMs; double txPeak; string txReportPath = "";   // real measurements only: start/end tick of the byte transfer, highest smoothed speed seen

    bool txAnimating;   // particles start only when bytes really flow
    string lastTx = "";   // kept so details stay visible after cancel or failure

    void ShowTx(Prog p)
    {
        if (!txAnimating && p.Done > 0) { txAnimating = true; SendParticle.BeginTransfer(); }
        double pct = p.Total == 0 ? 100 : 100.0 * p.Done / p.Total;
        txTotal = p.Total;
        double speed = txRate.Update(p.Done, Environment.TickCount64);
        if (speed > txPeak) txPeak = speed;
        // The 5 automatic resumes are for links that give no progress. An attempt that really moved 8 MB or more gives its try back, so a flaky link that keeps advancing is not stopped halfway.
        if (autoTries > 0) { if (autoBase < 0) autoBase = p.Done; else if (p.Done - autoBase >= (8L << 20)) { autoTries = 0; autoBase = -1; } } else autoBase = -1;
        double secs = (Environment.TickCount64 - txStartMs) / 1000.0;
        double avg = secs >= 2 && p.Done > 0 ? p.Done / secs : 0;
        TxBar.Value = pct; TxPercent.Text = $"{pct:0}%";
        if (!string.IsNullOrEmpty(p.File)) TxFile.Text = $"{p.File}  ({Fmt(p.FileSize)}, file {p.Index} of {p.Count}, {Math.Max(0, p.Count - p.Index)} more after this)";
        SendParticle.SetProgress(pct);
        string fullStat = $"{Fmt(p.Done)} of {Fmt(p.Total)} ({Fmt(Math.Max(0, p.Total - p.Done))} left)  •  Speed {(speed > 0 ? Fmt(speed) + "/s" : "—")}  •  Average {(avg > 0 ? Fmt(avg) + "/s" : "—")}  •  Estimated time: {AppInfo.Eta(p.Total - p.Done, speed)}"
            + (p.Count > 0 ? $"\nFiles: {Math.Max(0, p.Index - 1)} finished, {Math.Max(0, p.Count - p.Index + 1)} left" : "")
            + (NetMonitor.Latest is { Warning.Length: > 0 } nl ? "\n" + nl.Warning : "");
        // Basic: only the speed and the time left (a network warning is still shown, it is about safety of the transfer)
        TxStat.Text = InfoAdv ? fullStat : $"Speed {(speed > 0 ? Fmt(speed) + "/s" : "—")}  •  Time left: {AppInfo.Eta(p.Total - p.Done, speed)}" + (NetMonitor.Latest is { Warning.Length: > 0 } nl2 ? "\n" + nl2.Warning : "");
        ShowTxIntel(p, speed);
        lastTx = TxFile.Text + "\n" + fullStat;
    }

    // Task 10: "transfer information", hidden until the person asks for it (same toggle on the send and the receive screen).
    // Every value is real: Adaptive.Latest comes from the running AdaptiveSession; wire bytes (Prog.WireBytes) are counted from the bytes that crossed the network, bytes skipped because the other device already has them are not in it;
    // original-data speed (Prog.OrigSpeed) exists only while compression really runs. A value that is not measured is not shown.
    // Settings > Transfer information. Basic (default) = only the speed and the time left. Advanced = every detail (what was shown before).
    // The same choice is a small drop-down on the send and the receive screen ("Basic v" / "Advanced v").
    Prog? lastTxProg, lastRxProg; double lastRxSpeed, lastRxAvg;
    bool InfoAdv => cfg.InfoAdvanced;
    void ApplyInfoMode()
    {
        string label = InfoAdv ? "Advanced ▾" : "Basic ▾";
        TxTechBtn.Content = label; RxInfoBtn.Content = label;
        var vis = InfoAdv ? Visibility.Visible : Visibility.Collapsed;
        TxTech.Visibility = vis; RxInfo.Visibility = vis; TxFile.Visibility = vis; RxDetailGrid.Visibility = vis;
        if (InfoAdv)
        {
            if (lastTxProg != null) TxTech.Text = TransferInfo(lastTxProg, txRate.Speed, txPeakAvg(lastTxProg), txPeak);
            if (lastRxProg != null) RxInfo.Text = TransferInfo(lastRxProg, lastRxSpeed, lastRxAvg, rxPeak);
        }
        if (InfoModeBox.SelectedIndex != (InfoAdv ? 1 : 0)) { bool l = loadingSettings; loadingSettings = true; InfoModeBox.SelectedIndex = InfoAdv ? 1 : 0; loadingSettings = l; }
    }
    void SetInfoMode(bool adv) { cfg.InfoAdvanced = adv; SaveSettings(); ApplyInfoMode(); }
    void InfoMode_Changed(object s, SelectionChangedEventArgs e) { if (loadingSettings || InfoModeBox.SelectedIndex < 0) return; SetInfoMode(InfoModeBox.SelectedIndex == 1); }
    void ShowInfoMenu(FrameworkElement anchor)
    {
        var m = new MiMenu();
        var b = new ToggleMenuFlyoutItem { Text = "Basic: speed and time left", IsChecked = !InfoAdv };
        var a = new ToggleMenuFlyoutItem { Text = "Advanced: all details", IsChecked = InfoAdv };
        b.Click += (_, _) => SetInfoMode(false); a.Click += (_, _) => SetInfoMode(true);
        m.Items.Add(b); m.Items.Add(a); m.ShowAt(anchor);
    }
    void TxTech_Click(object s, RoutedEventArgs e) => ShowInfoMenu(TxTechBtn);
    void RxInfo_Click(object s, RoutedEventArgs e) => ShowInfoMenu(RxInfoBtn);

    static string BottleneckText(Bottleneck b) => b switch
    {
        Bottleneck.Network => "Network is limiting transfer speed.",
        Bottleneck.SourceDisk => "Storage on the sending device is limiting transfer speed.",
        Bottleneck.DestinationDisk => "Storage on the receiving device is limiting transfer speed.",
        Bottleneck.Cpu => "The processor is limiting transfer speed.",
        Bottleneck.Memory => "Reducing memory consumption.",
        _ => ""
    };

    void ShowTxIntel(Prog p, double uiSpeed)
    {
        lastTxProg = p;
        if (!InfoAdv) return;   // nothing is built in Basic mode
        TxTech.Text = TransferInfo(p, txRate.Speed, txPeakAvg(p), txPeak);
    }
    double txPeakAvg(Prog p) { double secs = (Environment.TickCount64 - txStartMs) / 1000.0; return secs >= 2 && p.Done > 0 ? p.Done / secs : 0; }

    string TransferInfo(Prog p, double speed, double avg, double peak)
    {
        var st = Adaptive.ActiveSessions > 0 ? Adaptive.Latest : null;
        var t = new List<string>();
        string bt = st == null ? "" : BottleneckText(st.Bottleneck);
        if (bt != "") t.Add(bt); else if (st != null && st.Explanation != "" && st.Explanation != "Starting") t.Add(st.Explanation);
        if (p.OrigSpeed > 0 && p.WireBytes > 0) t.Add($"Using efficient compression: {Fmt(p.WireBytes)} on the network for the data so far ({Fmt(p.OrigSpeed)}/s of original data).");
        t.Add($"Speed now {(speed > 0 ? Fmt(speed) + "/s" : "—")}   •   average {(avg > 0 ? Fmt(avg) + "/s" : "—")}   •   peak {(peak > 0 ? Fmt(peak) + "/s" : "—")}");
        t.Add($"Original data: {Fmt(p.Total)}   •   done {Fmt(p.Done)}   •   left {Fmt(Math.Max(0, p.Total - p.Done))}");
        t.Add(p.WireBytes > 0 ? $"On the network: {Fmt(p.WireBytes)} (bytes skipped because the other device already has them are not counted)" : "On the network: not measured yet");
        if (p.Count > 0) t.Add($"Files: {Math.Max(0, p.Index - 1)} finished, {Math.Max(0, p.Count - p.Index + 1)} left of {p.Count}");
        if (st != null)
        {
            t.Add($"Profile: {st.Selected}" + (st.Selected == PerfProfile.Adaptive ? $" (now acting as {st.Effective})" : "") + $"   •   tier {st.Tuning.Tier}");
            t.Add($"Chunk {Fmt(st.Tuning.ChunkBytes)}   •   streams in use now {Math.Max(1, Adaptive.ActiveStreams)} (up to {st.ActiveStreams} for big files)   •   compression advice level {st.Tuning.CompressionLevel}");
            if (st.PeakBps > 0) t.Add($"Measured by the engine on the network: peak {Fmt(st.PeakBps)}/s, average {Fmt(st.AverageBps)}/s");
            if (st.Technical != "") t.Add(st.Technical);
        }
        else t.Add("Adaptive engine: no live measurement yet");
        return string.Join("\n", t);
    }

    async void Cancel_Click(object s, RoutedEventArgs e)
    {
        if (txCts == null || CancelBtn.IsEnabled == false) return;
        if (!await Confirm("Cancel this transfer?", "The receiver keeps files that already finished. The file in progress is discarded.", "Cancel transfer", "Keep sending")) return;
        CancelBtn.IsEnabled = false; TxStat.Text = "Cancelling…";
        txCts?.Cancel();
    }

    void ShowTxResult(string glyph, Brush dot, string title, string msg, string details, bool failed)
    {
        TxLive.Visibility = Visibility.Collapsed;
        TxResIcon.Glyph = glyph; TxResDot.Fill = dot; TxResTitle.Text = title; TxResMsg.Text = msg; TxResDetails.Text = details;
        TxAgainBtn.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        TxDeviceBtn.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        DoneBtn.Content = failed ? "Back to home" : "Done";
        TxResult.Visibility = Visibility.Visible;
    }

    Brush Res(string key) => (Brush)Application.Current.Resources[key];

    // Completion summary tiles. Every number is measured: files confirmed by the receiver, bytes sent, wall-clock time of the byte transfer.
    void FillTxSummary(int files, long bytes, int notSent)
    {
        double secs = Math.Max(0.001, (txEndMs - txStartMs) / 1000.0);
        string dur = UiKit.Duration(secs);
        var tiles = new List<(string label, string value)>
        {
            ("Files transferred", files.ToString("N0")), ("Data transferred", Fmt(bytes)), ("Duration", dur),
            ("Average speed", bytes > 0 && secs >= 1 ? Fmt(bytes / secs) + "/s" : "—"), ("Peak speed", txPeak > 0 ? Fmt(txPeak) + "/s" : "—"),
            ("Failed or skipped", notSent.ToString("N0"))
        };
        UiKit.StatGrid(TxSummary, tiles);
        TxSummary.Visibility = Visibility.Visible;
        TxMoreBtn.Visibility = notSent == 0 ? Visibility.Visible : Visibility.Collapsed;
        TxReportBtn.Visibility = txReportPath.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void TxMore_Click(object s, RoutedEventArgs e) { items.Clear(); ResetSendView(); }   // same laptop stays connected, pick the next files

    void TxReport_Click(object s, RoutedEventArgs e)
    {
        try { if (File.Exists(txReportPath)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(txReportPath) { UseShellExecute = true }); }
        catch { }
    }

    void TxAgain_Click(object s, RoutedEventArgs e) => ResetSendView();   // back to the file picker, selection is kept
    void TxChangeDevice_Click(object s, RoutedEventArgs e) { ResetSendView(); ShowPage(ScanPage); StartScan(); }
    void Done_Click(object s, RoutedEventArgs e) { StopAll(); items.Clear(); ResetSendView(); ShowPage(HomePage); }

    // After a send that reached the end: what was sent leaves every send list, the rest stays for another try.
    string TrimSendList(IReadOnlyList<string> chosen, IReadOnlyCollection<string> badFiles, int unknownFailures)
    {
        var keep = SendListPolicy.Keep(chosen, badFiles, unknownFailures);
        var sent = new HashSet<string>(chosen.Except(keep, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        foreach (var it in items.Where(i => sent.Contains(i.FullPath)).ToList()) items.Remove(it);   // the list redraws its size and count line by itself
        spPaths.RemoveAll(sent.Contains);
        if (unknownFailures > 0) return "Your list is kept, because the other device did not say which files were not saved.";
        return keep.Count > 0 ? "Only the items that were not sent stay in your list." : "";
    }

    // Spec 23: only reports what is known on this laptop; unknown values say so.
    static string MigrationSummary(MigPlan plan, bool clean)
    {
        int folders = plan.Files.Select(f => Path.GetDirectoryName(f.rel)).Distinct().Count() + plan.EmptyDirs.Count;
        var s = $"\n\nSelected: {plan.Files.Count} file(s) in {folders} folder(s), {AppInfo.Fmt(plan.Bytes)}\n\nNew laptop checklist:";
        foreach (var c in plan.Included) s += $"\n- {c}: {(clean ? "transferred" : "check the problem list")}";
        if (plan.Excluded.Count > 0) s += "\n- Skipped by you: " + string.Join(", ", plan.Excluded);
        return s + "\n- Applications: install on the new laptop (unsupported apps: not available here)\n- Accounts: sign in yourself (Settings > Account setup)\n- App updates: check on the new laptop\n- Destination backup: not part of this migration\n- Folder Sync: separate, see its history file";
    }

    sealed record MigPlan(List<(string p, string rel)> Files, List<string> EmptyDirs, int Blocked, long Bytes, List<string> Included, List<string> Excluded, int JunkItems = 0, long JunkBytes = 0);

    // Complete migration, step by step: check the other laptop (battery, free space), scan read-only, ask about empty folders, show the final review. Returns null if blocked or cancelled.
    async Task<MigPlan?> PlanMigration(List<ScanRoot> roots, bool apps, bool skipDup, List<string> notSelected)
    {
        SendBtn.IsEnabled = false;
        try
        {
            PeerInfo peer;
            try { using var to = new CancellationTokenSource(TimeSpan.FromSeconds(8)); peer = await Sender.Probe(targetIp, targetCode, to.Token); }
            catch (Exception ex)
            {
                await Msg("Cannot check the other laptop", ex.Message.Contains("pairing code") ? "Wrong pairing code. Go back and enter the code shown on the receiving laptop." : "Make sure both laptops are on the same WiFi and the other laptop is still on the Receive screen.");
                return null;
            }
            if (peer.Busy) { await Msg("The other laptop is busy", "It is already receiving another transfer. Try again in a moment."); return null; }
            var mine = Battery.Read();
            var gate = MigrationGate.Check(mine, peer, targetName);
            if (gate.Result == GateResult.Blocked) { await Msg("Battery too low", gate.Message); return null; }
            if (gate.Result == GateResult.NeedConfirm && !await Confirm("Battery status unknown", gate.Message, "Continue", "Cancel")) return null;

            SendBtn.Content = "Scanning…";
            List<ScanResult> scans;
            migScanCts = new CancellationTokenSource();
            try
            {
                ShowScanOverlay($"Connected to {targetName}", "Connected", null, false);
                await Task.Delay(1300, migScanCts.Token);
                ShowScanOverlay("Searching for data to transfer...", "Scanning...", 0, true);
                var scanToken = migScanCts.Token; int scanDone = 0;
                scans = await Task.Run(() =>
                {
                    var list = new List<ScanResult>();
                    foreach (var r in roots)
                    {
                        scanToken.ThrowIfCancellationRequested();
                        list.Add(Scanner.Scan(r, scanToken));
                        int n = Interlocked.Increment(ref scanDone);
                        DispatcherQueue.TryEnqueue(() => SetScanPercent(n * 100 / Math.Max(1, roots.Count)));
                    }
                    return list;
                });
            }
            catch (OperationCanceledException) { HideScanOverlay(); return null; }
            var files = scans.SelectMany(x => x.Files).ToList();
            long bytes = scans.Sum(x => x.Bytes); int blocked = scans.Sum(x => x.Blocked), dupCount = 0;
            if (skipDup && files.Count > 1)
            {
                SendBtn.Content = "Checking duplicates…"; ShowScanOverlay("Searching for data to transfer...", "Checking for duplicate files...", null, true);
                var groups = await Task.Run(() => Duplicates.Find(files.Select(f => f.p), CancellationToken.None));
                var extra = Duplicates.Extras(groups); dupCount = extra.Count;
                bytes -= groups.Sum(g => g.Wasted);
                files = files.Where(f => !extra.Contains(f.p)).ToList();
            }
            HideScanOverlay();
            int deselected = 0;
            if (files.Count > 0 && CbPickFiles.IsChecked == true)
            {
                var pick = await ChooseFiles(files, scans.SelectMany(x => x.EmptyDirs).ToList()); if (pick == null) return null;
                deselected = files.Count - pick.Value.Files.Count; files = pick.Value.Files; bytes = pick.Value.Bytes;
            }
            long roomThere = peer.Placement && peer.FreeAll >= 0 ? peer.FreeAll : peer.FreeBytes;   // Phase 13: a new Move It places the data on any of its drives, so all fixed drives count
            if (roomThere >= 0 && bytes > roomThere)
            { await Msg("Not enough space on the other laptop", $"You selected {Fmt(bytes)} but the other laptop has {Fmt(roomThere)} free{(peer.Placement ? " on all its drives together" : " on its system drive")}. Free some space or select less."); return null; }

            var empties = scans.SelectMany(x => x.EmptyDirs).ToList(); bool includeEmpty = empties.Count > 0;   // empty folders come along, the review says so

            var red = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 68, 68));
            var panel = new StackPanel { Spacing = 4 };
            void Line(string t, Brush? br = null) { var tb = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap }; if (br != null) tb.Foreground = br; panel.Children.Add(tb); }
            Line($"To: {targetName}");
            Line($"Battery: this laptop {Battery.Describe(mine)}; {targetName} {(peer.HasBattery ? (peer.Battery >= 0 ? peer.Battery + "%" + (peer.Charging ? " (charging)" : "") : "not available") : "no battery")}");
            Line($"Free space on the other laptop: {(peer.FreeBytes >= 0 ? Fmt(peer.FreeBytes) : "not available")}" + (peer.Placement && peer.FreeAll >= 0 ? $" on its system drive, {Fmt(peer.FreeAll)} on all drives" : ""));
            if (peer.Placement) Line($"On {targetName} you will choose where the data goes: the same drives, one new drive, or a folder. Nothing is sent before that.");
            Line("");
            var included = new List<string>();
            foreach (var sc in scans)
            {
                if (!sc.Exists) { continue; }
                Line($"✓ {sc.Root.Name}: {sc.Files.Count} file(s), {Fmt(sc.Bytes)}");
                if (!included.Contains(sc.Root.Category)) included.Add(sc.Root.Category);
            }
            if (apps) { Line("✓ Installed apps list"); included.Add("App list"); }
            foreach (var sc in scans.Where(x => !x.Exists)) Line($"Not found on this laptop: {sc.Root.Name}");
            if (notSelected.Count > 0) Line("Not selected: " + string.Join(", ", notSelected));
            if (empties.Count > 0)
            {
                Line("");
                Line($"EMPTY FOLDER × {empties.Count}: {(includeEmpty ? "will be created on the other laptop" : "will be skipped")}", red);
                foreach (var d in empties.Take(8)) Line("EMPTY FOLDER  " + d, red);
                if (empties.Count > 8) Line($"… and {empties.Count - 8} more", red);
            }
            if (deselected > 0) Line($"{deselected} file(s) deselected by you.");
            if (blocked > 0) Line($"{blocked} item(s) left out for safety (passwords, keys, tokens, cookies).");
            if (dupCount > 0) Line($"{dupCount} exact duplicate file(s) will be skipped.");
            int junkN = scans.Sum(x => x.Junk); long junkB = scans.Sum(x => x.JunkBytes);
            if (junkN > 0) Line($"{junkN} junk item(s) ({Fmt(junkB)}) were left out: temporary files, picture-preview caches and unfinished downloads are of no use on the new laptop. You can change this in Settings.");
            if (scans.Any(x => x.Unreadable > 0)) Line($"{scans.Sum(x => x.Unreadable)} item(s) could not be read and will be left out.");
            Line("");
            Line($"Total: {files.Count} file(s), {Fmt(bytes)}" + (apps ? " (plus app list)" : ""));
            Line("Nothing on this laptop is changed or deleted. Estimated time is shown once the transfer starts.");

            dialogOpen = true; bool go;
            try
            {
                go = await new MiDialog
                {
                    Title = "Review before migration", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 380, Content = panel },
                    PrimaryButtonText = "Start migration", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
                }.ShowAsync() == ContentDialogResult.Primary;
            }
            finally { dialogOpen = false; }
            if (!go) return null;
            PeerInfo latest;
            try { using var again = new CancellationTokenSource(TimeSpan.FromSeconds(8)); latest = await Sender.Probe(targetIp, targetCode, again.Token); }
            catch (Exception ex) { await Msg("Cannot check the other laptop", Plain.Why(ex)); return null; }
            var recheck = MigrationGate.Check(Battery.Read(), latest, targetName);
            if (recheck.Result == GateResult.Blocked) { await Msg("Battery too low", recheck.Message); return null; }
            return new MigPlan(files, includeEmpty ? empties : new List<string>(), blocked, bytes, included, notSelected, junkN, junkB);
        }
        finally { HideScanOverlay(); SendBtn.IsEnabled = true; SendBtn.Content = "Send"; }
    }

    async void Send_Click(object s, RoutedEventArgs e)
    {
        var resumeSnap = resumeFiles; var resumeDirSnap = resumeDirs; resumeFiles = null; resumeDirs = null;
        bool resuming = resumeSnap != null;
        bool full = !resuming && ModeRadio.SelectedIndex == 2;
        var roots = new List<ScanRoot>(); var notSelected = new List<string>();
        if (full)
        {
            roots.AddRange(MigrationCatalog.Personal(CbDesktop.IsChecked == true, CbDocuments.IsChecked == true, CbDownloads.IsChecked == true, CbPictures.IsChecked == true, CbVideos.IsChecked == true, CbMusic.IsChecked == true));
            if (CbBrowser.IsChecked == true) roots.AddRange(MigrationCatalog.Browser());
            if (CbGames.IsChecked == true) roots.AddRange(MigrationCatalog.Games());
            if (CbDev.IsChecked == true) roots.AddRange(MigrationCatalog.DevSettings());
            if (CbDesktopLook.IsChecked == true)
            {
                var dlName = DeviceName; string dlNote = "";
                var dl = await Task.Run(() => DesktopLook.Stage(dlName, out dlNote));
                if (dl != null) roots.Add(dl);
                if (dlNote.Length > 0) await Msg("Desktop shortcuts and wallpaper", dlNote);
            }
            if (CbBluetooth.IsChecked == true)
            {
                var (bt, btNote) = await BluetoothMigration.StageAsync(DeviceName, CancellationToken.None);   // read only: the list of paired devices, never any pairing keys
                if (bt != null) roots.Add(bt);
                if (btNote.Length > 0) await Msg("Bluetooth devices", btNote);
            }
            foreach (var (cb, label) in new[] { (CbDesktop, "Desktop"), (CbDocuments, "Documents"), (CbDownloads, "Downloads"), (CbPictures, "Pictures"), (CbVideos, "Videos"), (CbMusic, "Music"), (CbBrowser, "Browser bookmarks"), (CbGames, "Game saves"), (CbDev, "Editor settings"), (CbApps, "App list") })
                if (cb.IsChecked != true) notSelected.Add(label);
            if (CbDesktopLook.IsChecked != true) notSelected.Add("Desktop shortcuts, wallpaper and Windows look");
            if (CbBluetooth.IsChecked != true) notSelected.Add("Bluetooth device list");
        }
        bool apps = full && CbApps.IsChecked == true;
        if (!resuming && ((!full && items.Count == 0) || (full && roots.Count == 0 && !apps))) { await Msg("Nothing selected", full ? "Tick at least one option." : "Add a file first."); return; }

        MigPlan? plan = null;
        if (full) { plan = await PlanMigration(roots, apps, CbSkipDup.IsChecked == true, notSelected); if (plan == null) return; }
        // Store edition: ask before winget reads the app list. "Not now" is fine: installed_apps.txt is still sent, only apps.json (one-click reinstall) is left out
        if (apps) await WingetConsent();

        PickPanel.Visibility = Visibility.Collapsed; SendingPanel.Visibility = Visibility.Visible; SendStageFull.Visibility = Visibility.Visible; UpdateHeaderStage();
        TxResult.Visibility = Visibility.Collapsed; TxLive.Visibility = Visibility.Visible;
        CancelBtn.IsEnabled = true;
        TxBar.Value = 0; TxPercent.Text = "0%"; TxFile.Text = ""; txRate.Reset(); autoBase = -1; txTotal = 0; txFiles = 0; txStartMs = Environment.TickCount64; txEndMs = 0; txPeak = 0; txReportPath = ""; lastTxProg = null; if (InfoAdv) TxTech.Text = "";
        txAnimating = false; SendParticle.Start(); SendParticle.SetDevice("Laptop"); SendParticle.Connect();
        TxDevices.Text = $"From {DeviceName}  →  To {targetName}  •  {ActiveLink(targetIp)}";
        SetWiredWatch(targetIp);
        txCts = new(); var token = txCts.Token; reconCts?.Cancel();
        var snapshot = full || resuming ? new List<(string path, bool folder)>() : items.Select(i => (path: i.FullPath, folder: i.Folder)).ToList();   // same tuple names on both sides: a differing name would be dropped and x.path would not compile
        lastTx = "";
        // the same transfer as a session record (Core), so other screens can show how it ended; it does not control the engine
        var session = SessionManager.Shared.Open(new DiscoveredDevice(DiscoveryChannel.LaptopReceiver, targetIp, targetName, Net.Port));
        session.Select();
        var prog = new Progress<Prog>(p => { ShowTx(p); session.Report(p); });   // created on the UI thread, so reports arrive on the UI thread (the sender reports every ~200 ms)
        string status = "Failed"; string device = targetName; var started = DateTime.Now;
        try
        {
            TxStat.Text = "Collecting files…";
            var files = resuming ? resumeSnap! : await Task.Run(async () =>
            {
                var l = new List<(string, string)>();
                if (plan != null) l.AddRange(plan.Files);
                foreach (var (path, folder) in snapshot)
                    if (!folder) l.Add((path, Path.GetFileName(path)));
                    else l.AddRange(Sender.Walk(path, Path.GetFileName(path.TrimEnd('\\', '/'))));
                if (apps)
                {
                    DispatcherQueue.TryEnqueue(() => TxStat.Text = "Exporting app list (may take a minute)…");
                    foreach (var f in await Sender.ExportApps()) l.Add((f, "AppList/" + Path.GetFileName(f)));
                }
                return l;
            });
            token.ThrowIfCancellationRequested();
            // Virus check (Settings, on by default): files with a finding are left out of this send and listed at the end. A resumed send was already checked the first time.
            var scanHits = new List<ScanHit>();
            if (cfg.VirusCheck && !resuming)
            {
                TxStat.Text = "Running safety check…";
                var (okFiles, hits) = await MalwareGate.FilterAsync(files, (d, n) => DispatcherQueue.TryEnqueue(() => TxStat.Text = $"Running safety check… {d} of {n}"), token);
                files = okFiles; scanHits = hits;
            }
            txFiles = files.Count;
            TxStat.Text = "Establishing Connection…";
            try { using var cto = new CancellationTokenSource(TimeSpan.FromSeconds(8)); using var link = CancellationTokenSource.CreateLinkedTokenSource(cto.Token, token); netPeerInst = (await Sender.Probe(targetIp, targetCode, link.Token)).Inst; TxStat.Text = "Connected (" + ActiveLink(targetIp) + "). Starting…"; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch { TxStat.Text = "Establishing Connection… (no answer yet, trying to send anyway)"; }
            try   // more than one route to the other laptop (for example Wi-Fi and a cable)? measure briefly and use the best one; with one route nothing happens
            {
                string routeNote = await NetRoutePick(token);
                if (routeNote != "") { TxDevices.Text = $"From {DeviceName}  →  To {targetName}  •  {ActiveLink(targetIp)}"; TxStat.Text = routeNote; }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch { }   // route choice is optional: the send goes on with the route it already had
            PendingStore.Save(targetName, files, resuming ? resumeDirSnap : plan?.EmptyDirs);
            session.Connected();
            var rep = await Sender.Send(targetIp, targetCode, DeviceName, files, prog, token, resuming ? resumeDirSnap : plan?.EmptyDirs, migration: full || resuming);   // Phase 13: the new laptop asks where the data goes
            txFiles = rep.Sent; txEndMs = Environment.TickCount64;
            // Final check (full migration / resume): compare EVERY file with the other laptop by SHA-256 and send again whatever is missing or different
            int finalOk = -1, repaired = 0; var stillMissing = new List<string>();
            if ((full || resuming) && rep.Checked)
            {
                TxStat.Text = $"Final check: comparing every file with {targetName}…";
                try { (finalOk, repaired, stillMissing) = await FinalCheckAndRepair(files, prog, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) { finalOk = -1; TxStat.Text = "The final check could not finish: " + Plain.Why(ex); }
            }
            TxBar.Value = 100; TxPercent.Text = "100%"; SendParticle.Complete();
            bool clean = finalOk >= 0 ? stillMissing.Count == 0 : rep.Clean; status = clean ? "Completed" : "Partial";
            session.Report(new Prog(txTotal, txTotal, 0));
            if (clean) session.Complete(); else session.Fail(SessionErrorKind.Other, "Some items were not sent.");
            if (clean) PendingStore.Clear();   // otherwise the manifest stays so the rest can be resumed
            if (clean && !full) MarkScheduledDone(snapshot.Select(x => x.path));
            string listNote = !full && !resuming ? TrimSendList(snapshot.Select(x => x.path).ToList(), rep.BadPaths.Concat(scanHits.Select(h => h.Path)).ToList(), rep.PeerSkipped + rep.PeerFailed) : "";
            var migSection = full ? MigrationReport.Sender(new MigrationSummary(rep.Sent, txTotal, finalOk, repaired, 0, plan?.JunkItems ?? 0, plan?.JunkBytes ?? 0, plan?.Blocked ?? 0, stillMissing)) : "";
            if (scanHits.Count > 0) migSection += "\n" + MalwareGate.Summary(scanHits, 500) + "\n";
            var saved = ReportStore.Save(ReportStore.Build(full ? "Complete migration" : "File transfer", DeviceName, targetName, started, DateTime.Now, txTotal, rep, status, ActiveLink(targetIp) + " (TCP)", plan?.Included, plan?.Excluded, plan?.Blocked ?? 0) + migSection);
            string details = $"Files confirmed by the other laptop: {rep.Sent}\nTotal size: {Fmt(txTotal)}"
                + (rep.EmptyFolders > 0 ? $"\nEmpty folders created: {rep.EmptyFolders}" : "")
                + (rep.Encrypted ? "\nThe connection was encrypted (AES-256-GCM)." : "\nNOT encrypted: the other laptop runs an older Move It. Use only on a network you trust.")
                + (rep.Checked ? "\nEvery file was verified with a SHA-256 checksum." : "\nChecksum verification was not available (the other laptop runs an older MoveIt).")
                + (finalOk >= 0 ? $"\nFinal check: {finalOk} of {files.Count} file(s) verified on {targetName}" + (repaired > 0 ? $" ({repaired} sent again and fixed)" : "") + (stillMissing.Count > 0 ? $"\n{stillMissing.Count} file(s) are still missing, for example: " + string.Join(", ", stillMissing.Take(5)) : "") : "")
                + (rep.Problems.Any(x => x.StartsWith("Warning:")) ? "\n" + string.Join("\n", rep.Problems.Where(x => x.StartsWith("Warning:")).Take(4)) : "")
                + (clean ? "" : $"\n\nNOT sent ({rep.NotSent}):\n - " + string.Join("\n - ", rep.Problems.Take(8)) + (rep.Problems.Count > 8 ? $"\n - … and {rep.Problems.Count - 8} more (see the report)" : ""))
                + (plan != null && plan.Blocked > 0 ? $"\n\n{plan.Blocked} item(s) were left out for safety (passwords, keys, tokens)." : "")
                + (scanHits.Count > 0 ? "\n\n" + MalwareGate.Summary(scanHits) : "")
                                + (full && plan != null ? MigrationSummary(plan, clean) : "")
                + (listNote != "" ? "\n\n" + listNote : "")
                + (saved != null ? "\n\nReport saved: " + saved : "");
            ShowTxResult(clean && scanHits.Count == 0 ? "\uE73E" : "\uE7BA", clean && scanHits.Count == 0 ? Res("OkBrush") : Res("WarnBrush"), clean ? (scanHits.Count == 0 ? "Transfer Complete" : "Complete, some files kept back") : "Completed with problems",
                clean ? $"Sent to {targetName}" : $"{Math.Max(rep.NotSent, stillMissing.Count)} item(s) were not sent", details, !clean);
            txReportPath = saved ?? "";
            FillTxSummary(rep.Sent, txTotal, rep.NotSent);
            if (clean && full && plan != null && finalOk == files.Count && scanHits.Count == 0) await OfferFreeUpOldLaptop(files);   // only after EVERY file was verified on the new laptop
        }
        catch (RemoteCancelledException)
        {
            status = "Cancelled"; SendParticle.Error(); session.Cancel();
            ShowTxResult("\uE711", Res("WarnBrush"), "Cancelled", "Cancelled by receiver", "The receiver stopped the transfer. Files that already finished are kept on the receiving laptop. Your list is kept, so you can try again.", true);
        }
        catch (OperationCanceledException)
        {
            status = "Cancelled"; SendParticle.Error(); session.Cancel();
            ShowTxResult("\uE711", Res("WarnBrush"), "Cancelled", "You cancelled the transfer", "Files that already finished are kept on the receiving laptop. The file in progress was discarded. Your list is kept, so you can try again.", true);
        }
        catch (Exception ex)
        {
            SendParticle.Error(); session.Fail(ex);
            ShowTxResult("\uE7BA", Res("ErrBrush"), "Transfer failed", Plain.Why(ex), ex.Message.Contains("pairing code") ? "Go back and enter the code shown on the receiving laptop." : useCable ? "Check that the cable is still connected and the receiving laptop is still on the Receive screen." : "Check that both laptops are on the same WiFi and the receiving laptop is still on the Receive screen.", true);
            StartReconnectWatch();
        }
        finally
        {
            CancelBtn.IsEnabled = true; txCts?.Dispose(); txCts = null;
            session.Cancel();   // does nothing when the session already ended above
            if (status is not ("Completed" or "Partial") && lastTx != "") TxResDetails.Text += "\n\nAt stop: " + lastTx;
            if (status is not ("Completed" or "Partial")) SaveSimpleReport("Send", DeviceName, device, started, txFiles, null, null, null, txTotal, status);
            HistoryStore.Add(new HistoryEntry(DateTime.Now, "Sent", device, txFiles, txTotal, status));
            if (status is "Completed" or "Partial") MarkTransferred();
        }
    }

    // ---------- receive ----------
    int rxGen; bool phoneMode, rxConnected, rxReceiving, rxFatal, rxEnded;   // rxEnded: a receive finished / was cancelled, its result is on screen: Back and Done go Home
    string peerName = "", peerType = ""; int rxCount; long rxTotal; Prog? rxLatest; long rxStartMs, terminalAt;
    readonly RateMeter rxRate = new(); double rxPeak;   // highest smoothed speed seen in this transfer (measured)
    string stage = "";    // staging folder of the current receive session (files land here first, then move to the folder the user picks)
    string savedTo = "";  // folder where the finished files really ended up

    static string IncomingRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "Incoming");

    static string NewStage()
    {
        var d = Path.Combine(IncomingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    // Moves finished files from the staging folder into target (keeps sub folders, renames duplicates). Unfinished .part files stay. Returns how many files moved.
    static int MoveStaged(string from, string target, string mode = "both")   // both | replace | skip (identical only)
    {
        int n = 0;
        if (!Directory.Exists(from)) return 0;
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList())
        {
            if (f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var to = Path.Combine(target, Path.GetRelativePath(from, f));
                if (File.Exists(to))
                {
                    if (mode == "replace") { File.Move(f, to, true); n++; continue; }
                    if (mode == "skip" && Duplicates.Hash(to) is { } h && h == Duplicates.Hash(f)) { File.Delete(f); continue; }
                }
                to = Net.UniquePath(to);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(f, to); n++;
            }
            catch { }
        }
        foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length).ToList())
            try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
        return n;
    }

    // If the app was closed or crashed while files were still in staging, put them in <save folder>\Recovered at the next start.
    void RecoverIncoming()
    {
        try
        {
            Net.CleanPartials();
            var root = IncomingRoot;
            var old = Directory.Exists(root) ? Directory.GetDirectories(root) : Array.Empty<string>();
            if (old.Length == 0) return;
            var target = Path.Combine(dest, "Recovered");
            _ = Task.Run(() =>
            {
                foreach (var d in old) { try { MoveStaged(d, target); Directory.Delete(d, true); } catch { } }
            });
        }
        catch { }
    }

    void SetRxState(string text) => RxStateText.Text = text;

    // waiting view (only code / QR) <-> full-screen live view (particles + transfer data)
    void ShowRxLive(bool live)
    {
        RxWaitView.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        RxLiveView.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        if (live) StopQrSpin(); else if (PhoneCard.Visibility == Visibility.Visible) StartQrSpin();
        if (live) { RxLiveView.UpdateLayout(); UpdateStageCenter(); }
        UpdateHeaderStage();
    }

    void ShowRxResult(bool on)
    {
        var v = on ? Visibility.Visible : Visibility.Collapsed;
        RxResultHead.Visibility = v; RxResult.Visibility = v; RxResDetails.Visibility = v;
    }

    // details panel (file, format, size, speed...) sits at the bottom. While receiving it shows for a few seconds and hides by itself;
    // hover / tap on the device icon (or on the panel) shows it again. After the transfer ends it stays (result + buttons).
    void ShowRxPanel(bool show) { RxBottom.Opacity = show ? 1 : 0; RxBottom.IsHitTestVisible = show; }
    void PulseRxPanel() { ShowRxPanel(true); rxPanelTimer.Stop(); }
    void RxBottom_PointerEntered(object s, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) { rxHover = true; rxPanelTimer.Stop(); }
    void RxBottom_PointerExited(object s, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) { rxHover = false; }

    // the device icon keeps ONE fixed place: in the free space above the (maximum height) details panel, so it never jumps when the panel changes
    void RxLive_SizeChanged(object s, SizeChangedEventArgs e) => UpdateStageCenter();
    void RxBottom_SizeChanged(object s, SizeChangedEventArgs e) { }
    void UpdateStageCenter()
    {
        double h = RxLiveView.ActualHeight; if (h <= 0) return;
        double top = 104, bottom = h - 300;                   // 104 = header (48) + status chips; ~300 px reserved for the details panel
        double center = bottom > top + 160 ? (top + bottom) / 2 : Math.Max(120, h * 0.3);
        Particle.CenterFraction = Math.Clamp(center / h, 0.15, 0.5);
    }

    void StartReceiving(bool phone)
    {
        bool defer = rxDefer; rxDefer = false;   // set by the Receive radar's link + QR buttons: the page opens when the QR is ready (ShowQr)
        StopAll(); int gen = ++rxGen;
        phoneMode = phone; rxFatal = false; savedTo = "";
        try { stage = NewStage(); } catch { stage = ""; }
        string recvDir = stage != "" ? stage : dest;   // fallback: save straight into the default folder
        var code = phone && rxAnywhere ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) : RandomNumberGenerator.GetInt32(1000000).ToString("D6"); phoneCode = code;   // from anywhere: a long code, 6 digits would be guessable on the internet DirectReset();
        CodeText.Text = code;
        CodeCard.Visibility = phone ? Visibility.Collapsed : Visibility.Visible;
        PhoneCard.Visibility = Visibility.Collapsed;
        RxTitle.Text = phone ? "Scan to send files" : "Ready to receive";
        RxName.Text = $"{(phone ? "Visible as" : "Nearby laptops can find you as")} {DeviceName}  •  {Net.LocalIp()}" + (linkActive ? useCable ? "  •  Cable" : "  •  Wireless" : "");
        ApplyLinkTexts();
        // the phone may ask for the code (when Allow did not go through), so the phone page must show it too
        if (phone && !rxAnywhere) { RxName.Text = $"Code for the Move It phone app: {code}"; RxName.FontSize = 20; }
        else RxName.ClearValue(TextBlock.FontSizeProperty);
        RxName.Visibility = phone && rxAnywhere ? Visibility.Collapsed : Visibility.Visible;
        RxDiagBtn.Visibility = phone ? Visibility.Visible : Visibility.Collapsed;
        RxInstallHint.Visibility = phone ? Visibility.Collapsed : Visibility.Visible;
        if (!phone) RxWhere.Visibility = Visibility.Collapsed;
        ResetRxView(phone ? "" : "Waiting for the other laptop…");
        if (!defer) ShowPage(RxPage);
        Action<RxEvent> raise = ev => DispatcherQueue.TryEnqueue(() => { if (gen == rxGen) OnRxEvent(ev); });
        Action<Prog> prog = p => OnRxProg(p, gen);
        if (phone)
        {
            web = new WebShare(code, recvDir, DeviceName, raise, prog) { AskPair = rxAnywhere ? null : AskPairAsync, ApproveUpload = rxAnywhere ? AskWebUploadAsync : null };   // same Wi-Fi: the person already chose this by showing the QR code and the sender scanned it, so no second Accept / Decline. From anywhere (internet link) every batch still needs Accept.
            try
            {
                web.StartWithRetry();
                StartWebQr(code);
            }
            catch (Exception ex)
            {
                try { web?.Stop(); } catch { }   // otherwise the port stays taken and the next try fails too
                web = null;
                RxStatus.Text = WebShare.StartError(ex);
                if (defer) { ShowPage(RxPage); FinishRxPending(); }   // show the reason on the Receive page
            }
            return;
        }
        rx = new Receiver(code, recvDir, raise, prog, DeviceName) { Approve = AskReceiveAsync, CheckDir = stage != "" ? dest : null, Placement = AskPlacementAsync };   // Placement (Phase 13): a full migration asks where its data goes
        rx.Start();
    }

    void ResetRxView(string status)
    {
        try { RxMultiReset(); } catch { }
        rxEnded = false;
        rxReceiving = false; rxConnected = false; rxTimer.Stop(); rxPollTimer.Stop();
        Particle.Stop(); HideRxPill(); ShowRxLive(false); rxPanelTimer.Stop(); rxPanelOk = false; ShowRxPanel(false);
        ShowRxResult(false); RxProgCard.Visibility = Visibility.Collapsed; RxCancelBtn.Visibility = Visibility.Collapsed;
        InstallBtn.Visibility = Visibility.Collapsed; RxNote.Visibility = Visibility.Collapsed;
        RxDevice.Text = RxFile.Text = RxFormat.Text = RxSize.Text = RxFiles.Text = "—";
        RxBar.Value = 0; RxPercent.Text = "0%"; RxCancelBtn.IsEnabled = true;
        RxStatus.Text = status; SetRxState("Waiting");
    }

    // called from background threads: only store the latest snapshot, the UI timer applies it every ~120 ms
    void OnRxProg(Prog p, int gen)
    {
        if (Volatile.Read(ref rxActiveN) <= 1) RxSessionProgress(p);   // the Receive radar's record of this transfer (SendReceiveFlow.cs); it only follows a single transfer
        RxLog.Write("OnRxProg", $"gen={gen} rxGen={rxGen} done={p.Done} total={p.Total} receiving={rxReceiving} connected={rxConnected}");
        if (gen != rxGen) { RxLog.Write("OnRxProg", "DROPPED: old generation", true); return; }
        if (!phoneMode && p.Id != "")   // laptop receive: one report per device, applied by RxMultiTick (RxMultiUi.cs)
        {
            rxLatestById[p.Id] = p;
            DispatcherQueue.TryEnqueue(() => { if (gen == rxGen && !rxTimer.IsRunning) rxTimer.Start(); });
            return;
        }
        TrayProgress("receiving", p);
        if (Environment.TickCount64 - terminalAt < 400 && p.Total > 0 && p.Done >= p.Total && !rxReceiving) return; // late final report after Complete
        Volatile.Write(ref rxLatest, p);
        DispatcherQueue.TryEnqueue(() => { if (gen == rxGen && !rxTimer.IsRunning) rxTimer.Start(); });
    }

    void RxTick()
    {
        if (!phoneMode) { RxMultiTick(); return; }
        var p = Interlocked.Exchange(ref rxLatest, null);
        if (p == null) return;
        RxLog.Write("RxTick", $"done={p.Done} total={p.Total} receiving={rxReceiving}");
        if (!rxReceiving) EnterReceiving();
        double pct = p.Total == 0 ? 100 : 100.0 * p.Done / p.Total;
        double speed = rxRate.Update(p.Done, Environment.TickCount64);
        if (speed > rxPeak) rxPeak = speed;
        double rxSecs = (Environment.TickCount64 - rxStartMs) / 1000.0;
        double rxAvg = rxSecs >= 2 && p.Done > 0 ? p.Done / rxSecs : 0;
        RxBar.Value = pct; RxPercent.Text = $"{pct:0}%"; Particle.SetProgress(pct);
        string rxSpeedText = speed > 0 ? Fmt(speed) + "/s" : "—";
        if (InfoAdv)
        {
            RxStat.Text = $"{Fmt(p.Done)} of {Fmt(p.Total)} ({Fmt(Math.Max(0, p.Total - p.Done))} left)";
            RxSpeed.Text = rxSpeedText + (rxAvg > 0 ? "  •  avg " + Fmt(rxAvg) + "/s" : "");
            RxEta.Text = "Estimated time: " + AppInfo.Eta(p.Total - p.Done, speed) + (p.Count > 0 ? $"  •  {Fmt(p.FileSize)}  •  File {p.Index} of {p.Count}, {Math.Max(0, p.Index - 1)} finished, {Math.Max(0, p.Count - p.Index + 1)} left" : "");
        }
        else { RxStat.Text = ""; RxSpeed.Text = "Speed " + rxSpeedText; RxEta.Text = "Time left: " + AppInfo.Eta(p.Total - p.Done, speed); }   // Basic
        RxSize.Text = Fmt(p.Total);
        lastRxProg = p; lastRxSpeed = speed; lastRxAvg = rxAvg; if (InfoAdv) RxInfo.Text = TransferInfo(p, speed, rxAvg, rxPeak);
        if (!string.IsNullOrEmpty(p.File)) { RxFile.Text = p.File; RxFormat.Text = AppInfo.FormatOf(p.File); }
        if (p.Count > 0) RxFiles.Text = $"{p.Index} of {p.Count}";
    }


    // Backup: while a phone is connected, ask the web server every 0.5 s what it has really received.
    // Even if one progress callback is lost, the live screen still shows percent, speed and the Cancel button.
    void RxPoll()
    {
        if (web == null || !phoneMode || !rxConnected) { RxLog.Write("RxPoll", $"skipped: web={(web != null)} phoneMode={phoneMode} connected={rxConnected}"); if (!rxConnected) rxPollTimer.Stop(); return; }
        var p = web.Snapshot();
        RxLog.Write("RxPoll", p == null ? "snapshot=null" : $"snapshot done={p.Done} total={p.Total} receiving={rxReceiving}");
        if (p == null || p.Total <= 0) return;
        if (!rxReceiving && p.Done <= 0) return;
        Volatile.Write(ref rxLatest, p); RxTick();
    }

    void ShowWaitingForFiles()
    {
        // nothing is being received yet, so there is nothing to report: no "0% / Waiting for the files..." card, no empty File / Format / Size row, no Cancel bar.
        // Only the connected device stays on screen (the chips at the top). The details panel appears by itself when the first file arrives (EnterReceiving).
        RxProgCard.Visibility = Visibility.Collapsed; RxCancelBtn.Visibility = Visibility.Collapsed;
        RxPercent.Text = "0%"; RxBar.Value = 0; RxSpeed.Text = "—"; RxEta.Text = "";
        RxStat.Text = peerName == "" ? "" : "Connected to " + peerName;
        rxPanelOk = false; ShowRxPanel(false);
    }

    void EnterReceiving()
    {
        rxEnded = false;
        if (!rxConnected) { rxConnected = true; ShowRxLive(true); Particle.Start(); Particle.SetDevice(peerType); Particle.Connect(); }   // e.g. 2nd phone batch without a new Connected event
        rxReceiving = true; rxPanelOk = true; HideRxPill(); Particle.BeginTransfer(); Particle.SetProgress(0); PulseRxPanel(); rxRate.Reset(); rxStartMs = Environment.TickCount64; rxPeak = 0; lastRxProg = null; if (InfoAdv) RxInfo.Text = "";
        ShowRxResult(false); InstallBtn.Visibility = Visibility.Collapsed;
        RxProgCard.Visibility = Visibility.Visible; RxCancelBtn.Visibility = Visibility.Visible; RxCancelBtn.IsEnabled = true;
        RxStatus.Text = $"Receiving from {(peerName == "" ? "device" : peerName)}…"; SetRxState("Receiving");
        CloseAllowWait();
    }

    void OnRxEvent(RxEvent ev)
    {
        if (!phoneMode && ev.Id != "") { RxMultiEvent(ev); return; }   // laptop receive: one row per device (RxMultiUi.cs)
        switch (ev.State)
        {
            case RxState.Listening:
                if (ev.Message != "") { RxNote.Text = ev.Message; RxNote.Visibility = Visibility.Visible; }
                if (ev.Message.StartsWith("Nearby search is not available")) RxName.Text = $"Not visible to nearby search. Type this address on the other laptop: {Net.LocalIp()}";
                break;
            case RxState.Connected:
                peerName = ev.Device; peerType = ev.DeviceType; rxCount = ev.Count; rxTotal = ev.Total;
                RxNote.Visibility = Visibility.Collapsed; ShowRxResult(false); InstallBtn.Visibility = Visibility.Collapsed;
                RxDevice.Text = $"{peerName} • {peerType}";
                if (rxTotal > 0) RxSize.Text = Fmt(rxTotal);
                if (rxCount > 0) RxFiles.Text = $"0 of {rxCount}";
                rxConnected = true;
                ShowRxLive(true); rxPanelOk = false; ShowRxPanel(false); Particle.Start(); Particle.SetDevice(peerType); Particle.Connect();
                if (phoneMode) { ShowWaitingForFiles(); rxPollTimer.Start(); }   // phone: the details panel is there from the first second
                RxStatus.Text = ev.Message; SetRxState("Connected");
                CloseAllowWait();
                break;
            case RxState.Receiving:
                if (!rxReceiving) EnterReceiving();
                break;
            case RxState.Complete: case RxState.Cancelled: case RxState.Failed: case RxState.Disconnected:
                FinishRx(ev); break;
        }
    }

    void FinishRx(RxEvent ev)
    {
        CloseAllowWait();
        bool was = rxReceiving;
        if (!(ev.State == RxState.Disconnected && !was)) RxSessionFinish(ev);
        if (ev.Device != "") peerName = ev.Device;
        rxReceiving = false; rxConnected = false; rxTimer.Stop(); rxPollTimer.Stop(); terminalAt = Environment.TickCount64;
        Interlocked.Exchange(ref rxLatest, null);
        RxProgCard.Visibility = Visibility.Collapsed; RxCancelBtn.Visibility = Visibility.Collapsed;
        rxFatal = ev.State == RxState.Failed && ev.Message.StartsWith("Cannot listen");

        if (ev.State == RxState.Disconnected && !was)   // phone page closed before sending anything: just go back to waiting
        { ResetRxView(phoneMode ? "" : ev.Message + ". Waiting…"); return; }

        bool wasLive = RxLiveView.Visibility == Visibility.Visible;
        ShowRxLive(true); rxPanelTimer.Stop(); rxPanelOk = true; ShowRxPanel(true); if (!wasLive) { Particle.Start(); Particle.SetDevice(peerType); }
        int gen = rxGen; string st = stage;

        string title, msg, details, glyph; Brush dot; string hist;
        RxOpenBtn.Visibility = Visibility.Collapsed; InstallBtn.Visibility = Visibility.Collapsed;
        if (ev.State == RxState.Complete)
        {
            Particle.Complete(); ShowRxPill(ev.Files is { Count: 1 } one ? "Received " + one[0].Name : $"Received {(ev.Files?.Count ?? 0)} files"); hist = "Completed"; glyph = "\uE73E"; dot = Res("OkBrush");
            var files = ev.Files ?? new List<ReceivedFile>();
            long size = ev.Total > 0 ? ev.Total : files.Sum(f => f.Size);
            string name = files.Count == 1 ? files[0].Name : $"{files.Count} files";
            var exts = files.Select(f => AppInfo.FormatOf(f.Name)).Distinct().ToList();
            string fmt = files.Count == 1 ? AppInfo.FormatOf(files[0].Name) : exts.Count == 0 ? "—" : string.Join(", ", exts.Take(3)) + (exts.Count > 3 ? "…" : "");
            title = "Transfer Complete"; msg = ev.Message;
            if (was && size > 0)   // measured values only: wall-clock time since the first bytes arrived
            {
                double secs = Math.Max(0.001, (Environment.TickCount64 - rxStartMs) / 1000.0);
                string dur = UiKit.Duration(secs);
                msg += $"\nDuration {dur}" + (secs >= 1 ? $"  •  Average {Fmt(size / secs)}/s" : "") + (rxPeak > 0 ? $"  •  Peak {Fmt(rxPeak)}/s" : "");
            }
            if (web != null && web.Companion) msg += web.Encrypted ? "\nThe phone sent the file contents encrypted (AES-256-GCM)." : "\nNOT encrypted: the phone app or this laptop is an older version. Use only on a network you trust.";
            if (ev.Problems is { Count: > 0 } bad) { hist = "Partial"; title = "Completed with problems"; msg += "\nNot saved:\n" + Some(bad); }
            if (ev.Files?.Any(x => x.Name.StartsWith("MoveIt-Clipboard")) == true) msg += $"\nClipboard text received from {peerName}. The text is in the saved MoveIt-Clipboard file.";
            details = "Choose where to save the files…";
            RxSize.Text = Fmt(size); RxFile.Text = name; RxFormat.Text = fmt;
            HistoryStore.Add(new HistoryEntry(DateTime.Now, "Received", peerName == "" ? "Device" : peerName, files.Count, size, hist, peerType));
            MarkTransferred();
            SetRxState("Complete"); RxStatus.Text = "Complete";
            RxAgainBtn.Content = "Receive more";
            _ = OfferClipboardThen(files, st, peerName, () => SaveReceivedAsync(files.Count, st, gen, ev.Problems is not { Count: > 0 }));   // saves to the default folder
        }
        else
        {
            Particle.Error();   // cancelled / failed / disconnected: red stage + red X
            if (ev.State == RxState.Cancelled) { hist = "Cancelled"; title = "Transfer cancelled"; glyph = "\uE711"; dot = Res("ErrBrush"); details = "Files that finished before the cancel are kept. The file in progress was deleted."; SetRxState("Cancelled"); }
            else if (ev.State == RxState.Disconnected) { hist = "Disconnected"; title = "Device disconnected"; glyph = "\uE7BA"; dot = Res("ErrBrush"); details = "The connection dropped (WiFi off or out of range). Files that finished are kept."; SetRxState("Disconnected"); }
            else { hist = "Failed"; title = "Transfer failed"; glyph = "\uE7BA"; dot = Res("ErrBrush"); details = "Check that both devices are on the same WiFi, then try again."; SetRxState("Failed"); }
            msg = ev.Message + (was ? $"\nAt stop: {RxFile.Text}  •  {RxStat.Text}" : ""); RxStatus.Text = title;
            RxAgainBtn.Content = "Try again";
            if (was || ev.State != RxState.Failed || !rxFatal)
                HistoryStore.Add(new HistoryEntry(DateTime.Now, "Received", peerName == "" ? "Device" : peerName, 0, rxTotal, hist, peerType));
            _ = FlushAfterStopAsync(st, gen);   // finished files go to the default save folder
        }
        if (was)
        {
            int rxOk = ev.Files?.Count ?? 0, rxBad = ev.Problems?.Count ?? 0;
            long rxBytes = rxTotal > 0 ? rxTotal : (ev.Total > 0 ? ev.Total : (ev.Files?.Sum(f => f.Size) ?? 0));
            SaveSimpleReport("Receive", peerName == "" ? "Device" : peerName, DeviceName, DateTime.Now.AddMilliseconds(rxStartMs - Environment.TickCount64), Math.Max(rxCount, rxOk + rxBad), rxOk, rxBad, null, rxBytes, hist, ev.Problems, web?.PhoneSpeed);
        }
        RxResIcon.Glyph = glyph; RxResDot.Fill = dot; RxResTitle.Text = title; RxResMsg.Text = msg; RxResDetails.Text = details;
        ShowRxResult(true);
        if (ev.State != RxState.Complete)
        {
            rxEnded = true;
            if (ev.State == RxState.Cancelled)   // show the reason for a moment, then Home (never back to the scan / radar page)
            {
                int g0 = rxGen;
                _ = Task.Delay(3000).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
                {
                    if (g0 != rxGen || !rxEnded || rxReceiving || rxConnected || current != RxPage) return;
                    StopAll(); RxSessionCancel(); ShowPage(HomePage);
                }));
            }
        }
    }

    // After a COMPLETE transfer: ask where to save, then move the files from the staging folder.
    async Task SaveReceivedAsync(int count, string stageDir, int gen, bool allSaved)
    {
        string target = dest;
        try
        {
            var (mode, note) = await ChooseConflictMode(stageDir, target, rx?.Plan != null);
            if (stageDir != "") await Task.Run(() => MoveStaged(stageDir, target, mode));
            savedTo = target;
            if (rx?.Plan is { } placedPlan) { savedTo = placedPlan.OpenFolder ?? target; note += "\n" + placedPlan.DoneText(); }   // Phase 13: a migration went to the place the person chose
            if (gen != rxGen) return;
            RxResDetails.Text = $"Saved to: {target}{note}";
            RxOpenBtn.Visibility = Visibility.Visible;
            InstallBtn.Visibility = File.Exists(Path.Combine(target, "AppList", "apps.json")) ? Visibility.Visible : Visibility.Collapsed;
            if (cfg.OpenWhenDone) OpenDest();
            if (gen == rxGen && (DesktopLook.FindManifest(target) != null || BluetoothMigration.FindManifest(target) != null)) _ = OfferAfterReceive(target);   // the old laptop sent its desktop shortcuts, wallpaper or Bluetooth list
            else if (gen == rxGen && allSaved && InstallBtn.Visibility != Visibility.Visible) ShowTransferDone($"{count} file{(count == 1 ? "" : "s")} saved to {target}{note}");
        }
        catch (Exception ex)
        {
            if (gen == rxGen) RxResDetails.Text = "Could not save the files: " + Plain.Why(ex) + (stageDir != "" ? "\nThey are still in: " + stageDir : "");
        }
    }

    // After cancelled / failed / disconnected: finished files are kept in the default save folder.
    async Task FlushAfterStopAsync(string stageDir, int gen)
    {
        if (stageDir == "") return;
        var target = dest; int n = 0;
        try { n = await Task.Run(() => MoveStaged(stageDir, target)); } catch { }
        if (n > 0)
        {
            savedTo = target;
            if (gen == rxGen) { RxResDetails.Text += $"\nFinished files saved to: {target}"; RxOpenBtn.Visibility = Visibility.Visible; }
        }
    }

    void OpenDest() { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{(savedTo != "" ? savedTo : dest)}\"") { UseShellExecute = true }); } catch { } }

    void RxOpen_Click(object s, RoutedEventArgs e) => OpenDest();
    void RxAgain_Click(object s, RoutedEventArgs e) { savedTo = ""; if (rxFatal) StartReceiving(phoneMode); else ResetRxView(phoneMode ? "" : "Waiting for the other laptop…"); }
    async void RxDone_Click(object s, RoutedEventArgs e) { rxReceiving = false; if (rxEnded) { StopAll(); RxSessionCancel(); ShowPage(HomePage); return; } await GoBackAsync(); }

    void CancelRx() { RxCancelBtn.IsEnabled = false; RxStatus.Text = "Cancelling…"; SetRxState("Cancelling…"); if (phoneMode) web?.CancelTransfer(); else rx?.CancelTransfer(); }

    async void RxCancel_Click(object s, RoutedEventArgs e)
    {
        if (!rxReceiving && !rxConnected) return;
        if (!await Confirm("Cancel this transfer?", "Files that already finished are kept. The file in progress is deleted and the sender is told.", "Cancel transfer", "Keep receiving")) return;
        if (rxReceiving || rxConnected) CancelRx();
    }

    // ---------- Wi-Fi Direct (Phone to PC without a shared Wi-Fi) ----------
    string phoneCode = "";
    // The page body gets an explicit width (never wider than the window), so two-column steps can never run off the right edge.
    static void FitBody(ScrollViewer sv, StackPanel body)
    {
        double w = sv.ActualWidth; if (w < 120) return;
        if (body.Tag is string t && t == "compact") { body.Width = Math.Max(320, w - 16); return; }   // Local Chat: the whole page area
        body.Width = Math.Max(320, Math.Min(body.MaxWidth, w - 48));
    }

    void DirectReset() { DirectText.Text = "No shared Wi-Fi? Use Wi-Fi Direct"; DirectInfo.Visibility = Visibility.Collapsed; DirectBtn.IsEnabled = true; }

    async void Direct_Click(object s, RoutedEventArgs e)
    {
        if (web == null || phoneCode == "") return;
        DirectBtn.IsEnabled = false;
        if (LaptopDirect.On)
        {
            LaptopDirect.Stop(); DirectReset();
            ShowQr($"http://{Net.LocalIp()}:{WebShare.Port}/?c={phoneCode}");
            return;
        }
        DirectText.Text = "Starting Wi-Fi Direct…";
        var r = await LaptopDirect.StartAsync();
        if (!r.Ok)
        {
            DirectReset(); DirectInfo.Text = r.Error; DirectInfo.Visibility = Visibility.Visible; return;
        }
        string plain = $"http://{r.Ip}:{WebShare.Port}/?c={phoneCode}";
        ShowQr(plain + "&ssid=" + Uri.EscapeDataString(r.Ssid) + "&pass=" + Uri.EscapeDataString(r.Pass), "Wi-Fi Direct: scan with the Move It app");   // the password is only in the QR code, not shown as text
        DirectText.Text = "Stop Wi-Fi Direct"; DirectBtn.IsEnabled = true;
        DirectInfo.Text = "Open the Move It app on the phone and scan this code. The phone joins this laptop's own network for the transfer (no router needed). Windows may ask once to allow it."; DirectInfo.Visibility = Visibility.Visible;
    }

    async void ShowQr(string url, string? shown = null)
    {
        var png = await LogoQr.PngAsync(url, 8);
        var ms = new InMemoryRandomAccessStream();
        await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
        var bi = new BitmapImage(); await bi.SetSourceAsync(ms);
        QrImg.Source = bi; PhoneCard.Visibility = Visibility.Visible; StartQrSpin();
        shareUrl = shown == null ? url : ""; RxLink.Text = shown ?? url.Replace("http://", "");
        FinishRxPending();   // the QR is on the page: now the Receive page may open (link + QR buttons on the radar)
    }

    // slowly rotating gradient ring around the QR code
    Storyboard? qrSb;
    void StartQrSpin()
    {
        if (qrSb != null) return;
        var a = new DoubleAnimation { From = 0, To = 360, Duration = TimeSpan.FromSeconds(7), RepeatBehavior = RepeatBehavior.Forever, EnableDependentAnimation = true };
        Storyboard.SetTarget(a, QrSpin); Storyboard.SetTargetProperty(a, "Angle");
        qrSb = new Storyboard(); qrSb.Children.Add(a); qrSb.Begin();
    }
    void StopQrSpin() { qrSb?.Stop(); qrSb = null; }

    string shareUrl = "";
    async void CopyLink_Click(object s, RoutedEventArgs e)
    {
        if (shareUrl == "") return;
        var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(shareUrl);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
        CopyLinkText.Text = "Copied ✓"; await Task.Delay(1800); CopyLinkText.Text = "Copy link";
    }

    // ---------- setup (first run) ----------
    async void Firewall_Click(object s, RoutedEventArgs e)
    {
        if (!await AdminReady(StoreFeature.FirewallRule)) return;
        var r = await FirewallAllowFlow();   // Phase 9: preview, one Windows question, read back; the rule is for the local network only
        if (r == null) { FwStatus.Text = "Nothing was changed. You can also tap Allow when Windows asks the first time."; return; }
        FwStatus.Text = r.Ok ? "✓ " + r.Message + " Tap Continue." : r.Message + " You can also tap Allow when Windows asks the first time.";
    }


    // ---------- onboarding wizard ----------
    int step; const int LastStep = 5;
    StackPanel[] steps = Array.Empty<StackPanel>();

    Border Row(string glyph, string title, string desc, string c1 = "#FF2F80ED", string c2 = "#FF56CCF2")
    {
        Windows.UI.Color C(string h) => Windows.UI.Color.FromArgb(Convert.ToByte(h.Substring(1, 2), 16), Convert.ToByte(h.Substring(3, 2), 16), Convert.ToByte(h.Substring(5, 2), 16), Convert.ToByte(h.Substring(7, 2), 16));
        var g = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Top };
        g.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops = { new GradientStop { Color = C(c1), Offset = 0 }, new GradientStop { Color = C(c2), Offset = 1 } }
            }
        });
        g.Children.Add(new FontIcon { Glyph = glyph, FontSize = 20, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
        var t = new StackPanel { Spacing = 2 };
        t.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        t.Children.Add(new TextBlock { Text = desc, Opacity = 0.75, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(g); Grid.SetColumn(t, 1); row.Children.Add(t);
        return new Border { Style = (Style)Application.Current.Resources["GlassCard"], Padding = new Thickness(14, 10, 14, 10), Child = row };
    }

    void BuildSetup()
    {
        steps = new[] { Step0, StepMore, Step1, Step2, Step3, Step4 };   // the question "How will you use Move It?" comes right after the welcome
        BuildUseChoice();
        S0Host.Children.Add(Row("\uE72E", "Private by design", "Files travel between your laptops on your own WiFi by default. Nothing is uploaded to a Move It server. Internet features are optional and off until you turn them on."));
        S0Host.Children.Add(Row("\uE945", "Fast and simple", "No cables, no pen drives, no accounts. Just pair with a 6-digit code.", "#FF11998E", "#FF38EF7D"));
        S0Host.Children.Add(Row("\uE8B7", "Move everything", "Single files, whole folders, or your complete setup including your app list.", "#FF7A4DFF", "#FFB28DFF"));
        S0Host.Children.Add(Row("\uE946", "Windows will ask for permission once", "A \"Windows Security Alert\" may appear: Windows Firewall asks if Move It may talk to other devices on your Wi-Fi. Tap Allow access, or your phone and laptops cannot find this PC. It only opens your own network, not the internet.", "#FFF59E0B", "#FFFCD34D"));
        S1Host.Children.Add(Row("\uE896", "1. Open Receive on the new laptop", "It shows a 6-digit pairing code and waits for the other laptop."));
        S1Host.Children.Add(Row("\uE898", "2. Open Send on the old laptop", "The new laptop appears on the radar. Tap it and type the code. Not showing up? Use 'Enter pairing code or IP address' on that screen.", "#FF11998E", "#FF38EF7D"));
        S1Host.Children.Add(Row("\uE8E5", "3. Choose what to send", "Pick your files and tap Send. Watch the transfer animate on both laptops.", "#FF7A4DFF", "#FFB28DFF"));
        S2Host.Children.Add(Row("\uE8A5", "Single file", "Send just one file quickly."));
        S2Host.Children.Add(Row("\uE8B7", "Files and folders", "Pick any number of files and whole folders.", "#FF11998E", "#FF38EF7D"));
        S2Host.Children.Add(Row("\uE71D", "Complete migration", "Desktop, Documents, Downloads, Pictures and more, plus your installed apps list. On the new laptop tap 'Install all apps' to reinstall them in one go.", "#FF7A4DFF", "#FFB28DFF"));
        S2Host.Children.Add(Row("\uE8EA", "From your phone or tablet", "Scan the QR code on the Receive screen with your phone camera, then send one or many files. Works on Android and iPhone.", "#FFF59E0B", "#FFFCD34D"));
        ShowStep(0);
    }

    // First-run question: Move It as a plain file-transfer app, or with its extra tools. The answer decides if "More tools" is shown on the home page.
    bool useMore;
    void BuildUseChoice()
    {
        SMHost.Children.Clear();
        var accent = Windows.UI.Color.FromArgb(255, 47, 128, 237);
        var cards = new Grid { ColumnSpacing = 12 };
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var chips = new Grid { ColumnSpacing = 8, RowSpacing = 8, Visibility = Visibility.Collapsed };
        chips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); chips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tools = UtilCatalog().Where(g => g.head != "Device & Transfer").SelectMany(g => g.items).Take(8).ToList();
        for (int i = 0; i < tools.Count; i++)
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 128, 128, 128)) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new FontIcon { Glyph = tools[i].Glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
            var t = new TextBlock { Text = tools[i].Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(t, 1); row.Children.Add(t);
            if (i % 2 == 0) chips.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(row, i / 2); Grid.SetColumn(row, i % 2); chips.Children.Add(row);
        }
        var plain = (Button)null!; var more = (Button)null!;
        void Paint()
        {
            foreach (var (b, on) in new[] { (plain, !useMore), (more, useMore) })
            {
                b.BorderThickness = new Thickness(on ? 2 : 1);
                b.BorderBrush = on ? new SolidColorBrush(accent) : new SolidColorBrush(Windows.UI.Color.FromArgb(60, 128, 128, 128));
            }
            chips.Visibility = useMore ? Visibility.Visible : Visibility.Collapsed;
        }
        Button Choice(string glyph, string title, string desc, bool isMore)
        {
            var c = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            c.Children.Add(new FontIcon { Glyph = glyph, FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center });
            c.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
            c.Children.Add(new TextBlock { Text = desc, FontSize = 13, Opacity = 0.75, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var b = new Button { Content = c, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(16, 18, 16, 18), CornerRadius = new CornerRadius(16) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, title);
            b.Click += (_, _) => { useMore = isMore; Paint(); };
            return b;
        }
        plain = Choice("\uE8B7", "Just file transfer", "Send and receive files between laptops and phones. Nothing else on the home page.", false);
        more = Choice("\uE713", "Transfer and more tools", "Also clean junk, check storage, keep apps and drivers updated, and sync folders.", true);
        Grid.SetColumn(more, 1); cards.Children.Add(plain); cards.Children.Add(more);
        SMHost.Children.Add(cards); SMHost.Children.Add(chips);
        Paint();
    }

    void ShowStep(int i)
    {
        step = i;
        for (int k = 0; k < steps.Length; k++) steps[k].Visibility = k == i ? Visibility.Visible : Visibility.Collapsed;
        StepBack.Opacity = i == 0 ? 0 : 1; StepBack.IsHitTestVisible = i != 0;
        StepSkip.Visibility = i < 4 ? Visibility.Visible : Visibility.Collapsed;
        StepNext.Content = i == LastStep ? "Get started" : i == 4 ? "Continue" : "Next";
        Dots.Children.Clear();
        for (int k = 0; k <= LastStep; k++)
            Dots.Children.Add(new Border
            {
                Width = k == i ? 22 : 8, Height = 8, CornerRadius = new CornerRadius(4),
                Background = k == i ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 47, 128, 237)) : new SolidColorBrush(Windows.UI.Color.FromArgb(70, 160, 170, 190))
            });
    }

    void StepBack_Click(object s, RoutedEventArgs e) { if (step > 0) ShowStep(step - 1); }
    void StepSkip_Click(object s, RoutedEventArgs e) => ShowStep(4);   // jumps to "Allow network access"
    void StepNext_Click(object s, RoutedEventArgs e)
    {
        if (step < LastStep) { ShowStep(step + 1); return; }
        cfg.DeviceName = SetupName.Text.Trim(); cfg.MobileShare = SetupMobile.IsOn; cfg.WingetConsent = SetupWinget.IsOn; StoreEdition.WingetConsented = SetupWinget.IsOn; cfg.ShowUtilities = useMore; cfg.UtilRev = 1; cfg.SetupDone = true; SaveSettings();   // the answer on the first step decides if "More tools" shows on the home page
        RefreshSettingsUi(); UpdateUtilitiesHome(); ShowPage(HomePage);
    }

    // ---------- install apps on the new laptop ----------
    // Phase 12: no blanket "winget import". The user ticks the apps; settings are restored separately (src/Migration/AppsRestoreUi.cs).
    async void InstallApps_Click(object s, RoutedEventArgs e) => await AppsRestoreFlow();
}
