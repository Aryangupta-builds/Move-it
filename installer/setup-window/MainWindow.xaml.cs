using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MoveItSetup;

// MOVE IT installer + uninstaller window. Logic only; the look is in MainWindow.xaml (x:Name contract in CONTINUATION-PROMPT.md).
//   MOVE-IT-Setup.exe                        install  (runs the embedded Inno installer silently and shows REAL progress)
//   MOVE-IT-Uninstall.exe --uninstall        branded uninstall (copy of this exe, registered as the Windows "Uninstall" command)
//   MOVE-IT-Setup.exe --shot <dir>           saves a PNG of every page (used by the GitHub workflow to check the look)
public partial class MainWindow : Window
{
    const string UninstKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MoveIt_is1";   // Inno: AppId "MoveIt" + "_is1"
    const string UninstName = "MOVE-IT-Uninstall.exe";
    const double W = 960, H = 560;   // card size (particles live inside it)

    enum Mode { Install, Uninstall }
    Mode mode = Mode.Install;
    bool openedAsUninstaller;   // true: the window was started as the uninstaller, so "Keep Move It" closes it; false: reached through the "Uninstall" link, so it goes back
    string installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MOVE IT");
    string? shotDir, tmpSelf;
    bool busy, forceClose, progressVisible;
    Process? proc;
    FrameworkElement cur;
    readonly FrameworkElement[] pages;
    TaskCompletionSource<bool>? askTcs;

    // progress
    double target, shown;
    long totalBytes;
    readonly Dictionary<string, long> files = new(StringComparer.OrdinalIgnoreCase);
    int lastPct = -1;

    // animation loop
    sealed class Dot { public System.Windows.Shapes.Ellipse E = null!; public double X, Y, V, Ph, Amp; }
    readonly List<Dot> dots = new();
    readonly Random rnd = new();
    TimeSpan lastRender;
    double t, speed = 1, speedTarget = 1, ringA, ringB;

    // "Lite" look for weak PCs: no hardware drawing (render tier below 2), a remote session, 2 CPU cores or less, or 4 GB RAM or less.
    // Same window and colours; only the costly extras go: the blur and glow effects, most floating dots, and the animation runs at 30 frames a second.
    internal static bool Lite = DetectLite();
    static bool DetectLite()
    {
        try
        {
            if (App.Safe) return true;
            if (Environment.GetEnvironmentVariable("MOVEIT_SETUP_LITE") == "1") return true;
            if (Environment.GetEnvironmentVariable("MOVEIT_SETUP_LITE") == "0") return false;
            if ((System.Windows.Media.RenderCapability.Tier >> 16) < 2) return true;
            if (SystemParameters.IsRemoteSession) return true;
            if (Environment.ProcessorCount <= 2) return true;
            if (GC.GetGCMemoryInfo().TotalAvailableMemoryBytes <= 4400L * 1024 * 1024) return true;
        }
        catch { }
        return false;
    }

    public MainWindow()
    {
        var args = Environment.GetCommandLineArgs();
        string? Arg(string name) { int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        // uninstaller: --uninstall, or this exe was started under the name MOVE-IT-Uninstall.exe (Windows Settings > Uninstall, or a double click in the install folder)
        bool unin = args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
                    || string.Equals(Path.GetFileName(Environment.ProcessPath), UninstName, StringComparison.OrdinalIgnoreCase);
        openedAsUninstaller = unin;
        shotDir = Arg("--shot");
        string? tmpDir = Arg("--tmp");
        string? found = FindInstallDir();
        if (found != null && Directory.Exists(found)) installDir = found;

        // uninstall started from inside the install folder: run from a temp copy so the folder (and this exe) can be deleted
        if (unin && shotDir == null && tmpDir == null)
        {
            string? selfDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (selfDir != null && string.Equals(selfDir.TrimEnd('\\'), installDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string tmp = Path.Combine(Path.GetTempPath(), "MoveIt-uninstall-" + Guid.NewGuid().ToString("N")[..8] + ".exe");
                    File.Copy(Environment.ProcessPath!, tmp, true);
                    Process.Start(new ProcessStartInfo(tmp) { UseShellExecute = false, Arguments = "--uninstall --tmp \"" + installDir.TrimEnd('\\') + "\"" });
                    Environment.Exit(0);
                }
                catch { /* fall through: run from here */ }
            }
        }
        if (tmpDir != null) { installDir = tmpDir; tmpSelf = Environment.ProcessPath; }

        InitializeComponent();
        // SAFE MODE (after a failed or unfinished start): an ordinary opaque window instead of a transparent one; the blur / glow effects are removed below (Lite)
        if (App.Safe) { try { AllowsTransparency = false; Background = new SolidColorBrush(Color.FromRgb(5, 7, 13)); } catch (Exception ex) { App.Log("safe-mode window chrome", ex); } }
        string? themeArg = Arg("--theme");
        ApplyTheme(themeArg != null ? themeArg.Equals("light", StringComparison.OrdinalIgnoreCase) : WindowsIsLight());
        if (unin) SetUninstallChrome(true);   // window title + title bar say "Uninstall Move It" before the first frame is ever shown
        pages = new FrameworkElement[] { PageStart, PageCustom, PageProgress, PageDone, PageUConfirm, PageFeedback };
        foreach (var p in pages) { p.RenderTransform = new TranslateTransform(); p.Visibility = Visibility.Collapsed; }
        Shimmer.RenderTransform = new TranslateTransform();
        if (unin) mode = Mode.Uninstall;
        cur = mode == Mode.Uninstall ? PageUConfirm : PageStart;
        cur.Visibility = Visibility.Visible;

        LoadResources();
        PathBox.Text = installDir;
        PathBox.TextChanged += (_, _) => RefreshSpace();
        RefreshSpace();
        ConfirmNo.Content = "Cancel"; ConfirmYes.Content = "OK";
        // MOVE IT is already installed: the same big button updates it, with small Repair / Uninstall links under it
        if (mode == Mode.Install && (FindInstallDir() != null || Array.IndexOf(args, "--installed") >= 0))
        {
            StartTitle.Text = "Update Move It"; InstallBtn.Content = "Update"; Install2Btn.Content = "Update"; InstalledRow.Visibility = Visibility.Visible;
        }

        // a screen smaller than the 1000 x 600 window (1280 x 720 at 150 %, small tablets): the whole window is scaled down so it always fits
        try
        {
            var wa = SystemParameters.WorkArea;
            double fit = Math.Min(1.0, Math.Min((wa.Width - 16) / 1000.0, (wa.Height - 16) / 600.0));
            if (fit < 0.99 && fit > 0.3) { Root.LayoutTransform = new ScaleTransform(fit, fit); Width = Math.Floor(1000 * fit); Height = Math.Floor(600 * fit); }
        }
        catch { }
        if (Lite) { try { InstGlow.Effect = null; RingDotGlow.Effect = null; } catch { } }   // the blur / glow are redrawn by the CPU on a PC without hardware drawing
        TitleBar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };
        Card.SizeChanged += (_, _) => Card.Clip = new RectangleGeometry(new Rect(0, 0, Card.ActualWidth, Card.ActualHeight), 22, 22);
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    // window title, taskbar name and title-bar label: "Uninstall Move It" on the uninstall screen, "Move It Setup" otherwise
    void SetUninstallChrome(bool on)
    {
        string t = on ? "Uninstall Move It" : "Move It Setup";
        Title = t; TitleTxt.Text = t;
    }

    // ---------------------------------------------------------------- light / dark (follows Windows "Choose your default app mode")
    bool light;

    static bool WindowsIsLight()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"); return k?.GetValue("AppsUseLightTheme") is int v && v != 0; }
        catch { return false; }
    }

    // The XAML ships the dark palette as DynamicResource defaults; light mode swaps the brushes. Accent colours stay the same in both.
    // the dark brushes written in the XAML, kept the first time so the button can go back to them
    readonly Dictionary<string, object> darkSaved = new();
    static readonly string[] ThemeKeys = { "Muted", "TextMain", "Dim", "Faint", "ChipText", "GhostFg", "Line", "LineStrong", "LineHover", "GhostBg", "GhostBgHover", "HoverBg", "ChipBg", "ChipLine",
        "SwitchTrack", "SwitchThumb", "BoxBg", "BoxLine", "PanelBg", "ConfirmScrim", "TrackBg", "RingDots", "CardBg", "TitleGrad" };

    // the corner button: Windows' mode at the start, this switches it. Moon = go dark, sun = go light (the glyph shows what a press does).
    void Theme_Click(object s, RoutedEventArgs e) { ApplyTheme(!light); RecolorDots(); }

    void RecolorDots()
    {
        foreach (var d in dots)
            d.E.Fill = new SolidColorBrush(light ? Color.FromArgb((byte)(40 + rnd.Next(90)), 47, 100, 200) : Color.FromArgb((byte)(40 + rnd.Next(120)), 160, 210, 255));
    }

    void ApplyTheme(bool useLight)
    {
        if (darkSaved.Count == 0) foreach (var k in ThemeKeys) if (Resources.Contains(k)) darkSaved[k] = Resources[k];
        light = useLight;
        try { ThemeBtn.Content = useLight ? "\uE708" : "\uE706"; ThemeBtn.ToolTip = useLight ? "Switch to dark" : "Switch to light"; } catch { }
        if (!useLight) { foreach (var kv in darkSaved) Resources[kv.Key] = kv.Value; return; }
        void Set(string key, string hex) => Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        Set("Muted", "#4A5B78"); Set("TextMain", "#0F1B33"); Set("Dim", "#5E6F8C"); Set("Faint", "#7A8AA3");
        Set("ChipText", "#34445F"); Set("GhostFg", "#1F2D4A");
        Set("Line", "#240F1B33"); Set("LineStrong", "#330F1B33"); Set("LineHover", "#660F1B33");
        Set("GhostBg", "#0A0F1B33"); Set("GhostBgHover", "#160F1B33"); Set("HoverBg", "#140F1B33");
        Set("ChipBg", "#0C0F1B33"); Set("ChipLine", "#1A0F1B33");
        Set("SwitchTrack", "#D5DEEE"); Set("SwitchThumb", "#6B7B96");
        Set("BoxBg", "#FFFFFF"); Set("BoxLine", "#C5D0E4"); Set("PanelBg", "#FFFFFF"); Set("ConfirmScrim", "#CCE9EEF8");
        Set("TrackBg", "#1A0F1B33"); Set("RingDots", "#450F1B33");
        Resources["CardBg"] = new LinearGradientBrush(Color.FromRgb(0xF7, 0xFA, 0xFF), Color.FromRgb(0xE4, 0xEC, 0xF9), 90);
        Resources["TitleGrad"] = new LinearGradientBrush(Color.FromRgb(0x0F, 0x1B, 0x33), Color.FromRgb(0x2F, 0x7B, 0xFF), 0);
    }

    // ---------------------------------------------------------------- start-up
    void OnLoaded(object? s, RoutedEventArgs e)
    {
        for (int i = 0, n = Lite ? 18 : 70; i < n; i++)
        {
            double sz = 1.5 + rnd.NextDouble() * 2.8;
            var d = new Dot
            {
                E = new System.Windows.Shapes.Ellipse { Width = sz, Height = sz, Fill = new SolidColorBrush(light ? Color.FromArgb((byte)(40 + rnd.Next(90)), 47, 100, 200) : Color.FromArgb((byte)(40 + rnd.Next(120)), 160, 210, 255)) },
                X = rnd.NextDouble() * W, Y = rnd.NextDouble() * H, V = 8 + rnd.NextDouble() * 26, Ph = rnd.NextDouble() * 6.28, Amp = 4 + rnd.NextDouble() * 14
            };
            ParticleCanvas.Children.Add(d.E); dots.Add(d);
        }
        CompositionTarget.Rendering += OnFrame;

        // one intro moment: the card fades in, the logo pops
        Card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450)));
        var cs = new DoubleAnimation(.965, 1, TimeSpan.FromMilliseconds(550)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, cs); CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, cs);
        var pop = new DoubleAnimation(.45, 1, TimeSpan.FromMilliseconds(900)) { BeginTime = TimeSpan.FromMilliseconds(150), EasingFunction = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 5 } };
        IntroScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop); IntroScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

        if (shotDir != null) _ = RunShots(shotDir);
    }

    void OnClosed(object? s, EventArgs e)
    {
        CompositionTarget.Rendering -= OnFrame;
        if (tmpSelf != null)   // the temp copy of the uninstaller deletes itself after it exits
        {
            try { Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"" + tmpSelf + "\"") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
        }
    }

    void LoadResources()
    {
        try { using var r = Assembly.GetExecutingAssembly().GetManifestResourceStream("version.txt"); if (r != null) { using var sr = new StreamReader(r); VerTxt.Text = "v" + sr.ReadToEnd().Trim() + "  \u2022  setup window"; } } catch { }
        try
        {
            using var r = Assembly.GetExecutingAssembly().GetManifestResourceStream("size.txt");
            if (r == null) return;
            using var sr = new StreamReader(r);
            long.TryParse(sr.ReadLine()?.Trim(), out totalBytes);
            string? ln;
            while ((ln = sr.ReadLine()) != null)
            {
                int bar = ln.IndexOf('|');
                if (bar > 0 && long.TryParse(ln[..bar], out var sz)) files[ln[(bar + 1)..].Trim()] = sz;
            }
        }
        catch { }
    }

    static string? FindInstallDir()
    {
        try { using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(UninstKey); return (k?.GetValue("InstallLocation") as string)?.TrimEnd('\\'); }
        catch { return null; }
    }

    // ---------------------------------------------------------------- the one animation loop
    void OnFrame(object? s, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (WindowState == WindowState.Minimized) { lastRender = now; return; }   // nothing to draw while it is minimized
        if (Lite && (now - lastRender).TotalMilliseconds < 32) return;              // 30 frames a second on a weak PC instead of the full refresh rate
        double dt = (now - lastRender).TotalSeconds; lastRender = now;
        if (dt <= 0 || dt > .25) dt = .016;
        t += dt;
        speed += (speedTarget - speed) * Math.Min(1, dt * 2);
        ringA += dt * 42 * speed; ringB -= dt * 12 * speed;
        RingRot.Angle = ringA % 360; Ring2Rot.Angle = ringB % 360;
        double br = 1 + .03 * Math.Sin(t * 1.6);
        LogoScale.ScaleX = br; LogoScale.ScaleY = br;
        HaloGlow.Opacity = .72 + .28 * Math.Sin(t * 1.5);
        InstGlow.Opacity = .42 + .22 * Math.Sin(t * 2.2);
        Blob1T.X = 70 * Math.Sin(t * .23); Blob1T.Y = 50 * Math.Cos(t * .19);
        Blob2T.X = -80 * Math.Cos(t * .17); Blob2T.Y = -60 * Math.Sin(t * .21);
        Blob3T.X = 60 * Math.Sin(t * .13 + 1); Blob3T.Y = 40 * Math.Cos(t * .11);
        foreach (var d in dots)
        {
            d.Y -= d.V * speed * dt;
            if (d.Y < -10) { d.Y = H + 10; d.X = rnd.NextDouble() * W; }
            System.Windows.Controls.Canvas.SetLeft(d.E, d.X + Math.Sin(t * .6 + d.Ph) * d.Amp);
            System.Windows.Controls.Canvas.SetTop(d.E, d.Y);
        }
        if (progressVisible)
        {
            shown += (target - shown) * Math.Min(1, dt * 4);
            if (Math.Abs(target - shown) < .02) shown = target;
            int p = (int)shown;
            if (p != lastPct) { lastPct = p; PctTxt.Text = p.ToString(); }
            double tw = Track.ActualWidth, fw = tw * shown / 100.0;
            Fill.Width = fw;
            ((TranslateTransform)Shimmer.RenderTransform).X = (t % 1.8) / 1.8 * (fw + 90) - 90;
        }
    }

    // ---------------------------------------------------------------- page transitions
    async Task Go(FrameworkElement next)
    {
        if (cur == next) return;
        var old = cur; cur = next;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        old.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150)));
        ((TranslateTransform)old.RenderTransform).BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -22, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        await Task.Delay(150);
        old.Visibility = Visibility.Collapsed;
        next.Visibility = Visibility.Visible;
        next.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
        ((TranslateTransform)next.RenderTransform).BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(30, 0, TimeSpan.FromMilliseconds(380)) { EasingFunction = ease });
    }

    // ---------------------------------------------------------------- in-window dialog (no white Windows message boxes)
    Task<bool> Ask(string title, string text, string yes, string no)
    {
        ConfirmTitle.Text = title; ConfirmText.Text = text; ConfirmYes.Content = yes; ConfirmNo.Content = no;
        ConfirmLayer.Visibility = Visibility.Visible;
        ConfirmLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        askTcs = new TaskCompletionSource<bool>();
        return askTcs.Task;
    }
    void Answer(bool v) { ConfirmLayer.Visibility = Visibility.Collapsed; askTcs?.TrySetResult(v); askTcs = null; }
    void ConfirmYes_Click(object s, RoutedEventArgs e) => Answer(true);
    void ConfirmNo_Click(object s, RoutedEventArgs e) => Answer(false);

    async void OnClosing(object? s, CancelEventArgs e)
    {
        if (!busy || forceClose) return;
        e.Cancel = true;
        if (askTcs != null) return;
        bool inst = mode == Mode.Install;
        if (await Ask(inst ? "Stop setup?" : "Stop removing?", inst ? "Move It is not fully installed yet. Stop now?" : "Move It is only partly removed. Stop now?", "Stop", "Keep going"))
        {
            try { if (proc is { HasExited: false }) proc.Kill(true); } catch { }
            forceClose = true; Close();
        }
    }

    // ---------------------------------------------------------------- simple handlers
    void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object s, RoutedEventArgs e) => Close();
    async void Keep_Click(object s, RoutedEventArgs e)
    {
        if (openedAsUninstaller || busy) { Close(); return; }
        mode = Mode.Install; SetUninstallChrome(false);   // came here from the "Uninstall" link: back to the start / update screen
        await Go(PageStart);
    }
    async void Cust_Click(object s, RoutedEventArgs e) { RefreshSpace(); await Go(PageCustom); }
    async void Back_Click(object s, RoutedEventArgs e) => await Go(PageStart);
    async void Repair_Click(object s, RoutedEventArgs e) => await StartInstall();   // runs the same installer over the existing files
    async void UninstLink_Click(object s, RoutedEventArgs e) { mode = Mode.Uninstall; SetUninstallChrome(true); await Go(PageUConfirm); }

    void RefreshSpace()
    {
        try { var root = Path.GetPathRoot(PathBox.Text.Trim().Trim('"')); if (!string.IsNullOrEmpty(root)) SpaceTxt.Text = $"Needs about {Math.Max(1, totalBytes / 1048576)} MB.  Free on {root} {new DriveInfo(root).AvailableFreeSpace / 1073741824.0:0.0} GB"; } catch { SpaceTxt.Text = ""; }
    }

    void Browse_Click(object s, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Choose where to install Move It", InitialDirectory = PathBox.Text };
        if (d.ShowDialog() == true) PathBox.Text = d.FolderName.EndsWith("MOVE IT", StringComparison.OrdinalIgnoreCase) ? d.FolderName : Path.Combine(d.FolderName, "MOVE IT");
    }

    void Launch_Click(object s, RoutedEventArgs e)
    {
        // explorer.exe starts it with the normal (not administrator) token
        try { var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false }; psi.ArgumentList.Add(Path.Combine(installDir, "MoveIt.exe")); Process.Start(psi); } catch { }
        Close();
    }

    // ---------------------------------------------------------------- INSTALL
    async void Install_Click(object s, RoutedEventArgs e) => await StartInstall();

    async Task StartInstall()
    {
        string dir = PathBox.Text.Trim().Trim('"').TrimEnd('\\');
        if (dir.Length < 4 || !Path.IsPathRooted(dir) || dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            PathErr.Text = "Type a full folder path, like C:\\Program Files\\MOVE IT"; PathErr.Visibility = Visibility.Visible;
            await Go(PageCustom); return;
        }
        PathErr.Visibility = Visibility.Collapsed;
        installDir = dir; mode = Mode.Install;
        var tasks = new List<string>();
        if (DeskChk.IsChecked == true) tasks.Add("desktopicon");
        if (MenuChk.IsChecked == true) tasks.Add("startmenu");
        if (StartChk.IsChecked == true) tasks.Add("startup");

        busy = true; target = 3; shown = 0; lastPct = -1; speedTarget = 3.2;   // target 3: the bar moves from the first frame (it used to sit at 0% while the setup files were unpacked)
        ProgLabel.Text = "Installing Move It"; StatusTxt.Text = "Getting things ready…"; DetailTxt.Text = "";
        progressVisible = true;
        _ = Go(PageProgress);   // not awaited: the page change must not hold back the unpacking below

        string tmp = Path.Combine(Path.GetTempPath(), "MoveIt-setup-" + Guid.NewGuid().ToString("N"));
        string exe = tmp + ".exe", log = tmp + ".log";
        bool fresh = !Directory.Exists(installDir) || await Task.Run(() => DirSize(installDir)) == 0;
        int code = -1; string? err = null;
        using var cts = new CancellationTokenSource();
        Task? poll = null;
        try
        {
            poll = PollInstall(log, fresh, cts.Token);   // started BEFORE the unpacking, so the percentage already creeps forward during it
            using (var rs = Assembly.GetExecutingAssembly().GetManifestResourceStream("inner.exe") ?? throw new FileNotFoundException("Setup files are missing from this installer."))
            using (var fs = new FileStream(exe, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous)) await rs.CopyToAsync(fs, 1 << 20);   // 1 MB blocks: much quicker than the 80 KB default for a 120 MB file
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/CLOSEAPPLICATIONS", "/LOG=" + log, "/DIR=" + installDir, "/TASKS=" + string.Join(",", tasks) }) psi.ArgumentList.Add(a);
            proc = Process.Start(psi)!;
            await proc.WaitForExitAsync(); code = proc.ExitCode;
        }
        catch (Exception ex) { err = ex.Message; }
        finally
        {
            cts.Cancel();
            try { if (poll != null) await poll; } catch { }
            try { File.Delete(exe); } catch { }
        }

        if (code == 0)
        {
            StatusTxt.Text = "Finishing up…";
            try { await Task.Run(PostInstall); } catch { /* the app works without the branded uninstaller; Windows falls back to Inno's */ }
            target = 100; await WaitShown(99.5, 1800); StatusTxt.Text = "Done"; await Task.Delay(300);
            try { File.Delete(log); } catch { }
            busy = false; speedTarget = 1.4; progressVisible = false;
            SetDone(true, "Move It is ready", "Installed. Open it now and send your first file.");
        }
        else
        {
            busy = false; speedTarget = 1; progressVisible = false;
            SetDone(false, "Setup did not finish", err ?? $"Setup stopped (code {code}). Close any other installer and run Setup again.\nLog: {log}");
        }
        await Go(PageDone); PlayTick(code == 0);
    }

    // real progress: Inno's own log says which file it is installing; the size of the install folder grows the same way
    async Task PollInstall(string logPath, bool fresh, CancellationToken ct)
    {
        long pos = 0, doneBytes = 0; string carry = ""; string? statusNow = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string prefix = installDir.TrimEnd('\\') + "\\";
        var sw = Stopwatch.StartNew();

        void Parse(string line)
        {
            const string DF = "Dest filename:";
            int i = line.IndexOf(DF, StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
            {
                string p = line[(i + DF.Length)..].Trim();
                if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && files.TryGetValue(p[prefix.Length..], out var sz) && seen.Add(p[prefix.Length..])) doneBytes += sz;
                statusNow = "Copying Move It…";
            }
            else if (line.Contains("-- Icons entry --")) statusNow = "Creating shortcuts…";
            else if (line.Contains("-- Run entry --") || line.Contains("-- Registry entry --")) statusNow = "Finishing up…";
        }

        void Sample()
        {
            try
            {
                if (!File.Exists(logPath)) return;
                using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length <= pos) return;
                fs.Seek(pos, SeekOrigin.Begin);
                var buf = new byte[fs.Length - pos]; int n = fs.Read(buf, 0, buf.Length); pos += n;
                carry += Encoding.UTF8.GetString(buf, 0, n);
                int nl;
                while ((nl = carry.IndexOf('\n')) >= 0) { string line = carry[..nl].Trim(); carry = carry[(nl + 1)..]; Parse(line); }
            }
            catch { }
        }

        int tick = 0; long dirB = 0;
        while (!ct.IsCancellationRequested)
        {
            bool walk = fresh && (tick++ % (Lite ? 4 : 2) == 0);   // the install folder is measured every 0.5 s (1 s on a weak PC): the log shows the files in between
            await Task.Run(() => { Sample(); if (walk) dirB = DirSize(installDir); });
            double frac = totalBytes > 0 ? Math.Clamp(Math.Max(doneBytes, dirB) / (double)totalBytes, 0, 1) : 0;
            double pct = 4 + frac * 90;
            if (frac == 0) pct = 4 + Math.Min(8, sw.Elapsed.TotalSeconds * .8);   // no signal yet: creep a little so it never looks frozen
            if (frac >= .995) pct = 96;
            if (pct > target) target = Math.Min(pct, 99);
            if (statusNow != null) StatusTxt.Text = statusNow;
            if (totalBytes > 0) DetailTxt.Text = $"{frac * totalBytes / 1048576:0} MB of {totalBytes / 1048576:0} MB";
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
        }
    }

    // after Inno: keep a copy of this window as the uninstaller and make Windows' "Uninstall" button use it
    void PostInstall()
    {
        string self = Environment.ProcessPath ?? throw new InvalidOperationException();
        string dst = Path.Combine(installDir, UninstName);
        File.Copy(self, dst, true);
        using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(UninstKey, true);
        k?.SetValue("UninstallString", "\"" + dst + "\" --uninstall");
    }

    // ---------------------------------------------------------------- UNINSTALL
    async void Uninstall_Click(object s, RoutedEventArgs e)
    {
        busy = true; mode = Mode.Uninstall; target = 0; shown = 0; lastPct = -1; speedTarget = 3.2;
        ProgLabel.Text = "Removing Move It"; StatusTxt.Text = "Closing Move It…"; DetailTxt.Text = "";
        progressVisible = true;
        await Go(PageProgress);
        string? err = null; string unins = Path.Combine(installDir, "unins000.exe");
        try { fbVersion = FileVersionInfo.GetVersionInfo(Path.Combine(installDir, "MoveIt.exe")).FileVersion ?? ""; } catch { }   // for the optional feedback: read now, the file is gone after the uninstall
        try
        {
            await Task.Run(() => { foreach (var p in Process.GetProcessesByName("MoveIt")) { try { p.Kill(true); p.WaitForExit(4000); } catch { } } });
            if (!File.Exists(unins)) throw new FileNotFoundException("The Move It uninstaller was not found in " + installDir);
            long initial = Math.Max(1, await Task.Run(() => DirSize(installDir)));
            var psi = new ProcessStartInfo(unins) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" }) psi.ArgumentList.Add(a);
            proc = Process.Start(psi)!;
            StatusTxt.Text = "Removing files…";
            var p0 = proc;
            var waitTask = Task.Run(async () =>
            {
                await p0.WaitForExitAsync();   // Inno's uninstaller re-launches itself from %TEMP%: also wait until the engine file is gone
                var w = Stopwatch.StartNew();
                while (File.Exists(unins) && w.Elapsed.TotalSeconds < 30) await Task.Delay(200);
            });
            while (!waitTask.IsCompleted)
            {
                long left = await Task.Run(() => DirSize(installDir));
                target = Math.Max(target, Math.Min(95, 5 + (1.0 - (double)left / initial) * 90));
                DetailTxt.Text = $"{Math.Max(0, initial - left) / 1048576:0} MB of {initial / 1048576:0} MB removed";
                await Task.Delay(250);
            }
            await waitTask;
            if (File.Exists(unins)) throw new IOException("Windows could not remove everything. Close Move It and try again.");

            StatusTxt.Text = "Cleaning up…";
            bool wipeSettings = DelChk.IsChecked == true;   // read on the UI thread: a control cannot be touched inside Task.Run (that was the "different thread owns it" error)
            await Task.Run(() =>
            {
                if (wipeSettings)
                {
                    string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt");
                    foreach (var f in new[] { "settings.json", "history.json", "crash.log" }) { try { File.Delete(Path.Combine(d, f)); } catch { } }
                    try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }   // received files in Incoming are never touched
                }
                // the branded uninstaller copy and the install folder: the launching copy may still be closing, so try for up to 15 seconds
                for (int i = 0; i < 60; i++)
                {
                    try { var u = Path.Combine(installDir, UninstName); if (File.Exists(u) && !string.Equals(u, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) File.Delete(u); } catch { }
                    try { if (Directory.Exists(installDir)) { foreach (var f in Directory.EnumerateFiles(installDir)) { if (!string.Equals(f, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) { try { File.Delete(f); } catch { } } } if (!Directory.EnumerateFileSystemEntries(installDir).Any()) Directory.Delete(installDir); } } catch { }
                    if (!Directory.Exists(installDir) || !File.Exists(Path.Combine(installDir, UninstName))) break;
                    System.Threading.Thread.Sleep(250);
                }
            });
        }
        catch (Exception ex) { err = ex.Message; }

        if (err == null)
        {
            target = 100; await WaitShown(99.5, 1500); await Task.Delay(300);
            busy = false; speedTarget = 1.4; progressVisible = false;
            SetDone(true, "Move It removed", "It is gone from this PC. Thanks for trying it.");
        }
        else { busy = false; speedTarget = 1; progressVisible = false; SetDone(false, "Could not remove Move It", err); }
        if (err == null) { await Go(PageFeedback); return; }   // removed: one optional question first, then the done page
        await Go(PageDone); PlayTick(false);
    }

    // ---------------------------------------------------------------- uninstall feedback (optional and anonymous)
    // Only when the person presses "Send feedback". Sent: the ticked reasons, the star rating, the comment (max 500 characters), a random id made right now
    // (it is kept nowhere), the Move It version and the Windows build. No name, no e-mail, no file names, no IP stored by Move It.
    // It goes to the Move It Worker (/feedback), which passes it on to a Google Apps Script that collects it into ONE summary e-mail per month.
    const string FeedbackUrl = "https://young-art-3fe2.rr-surprise.workers.dev/feedback";
    string fbVersion = "";
    int fbRating;
    void FbStar_Click(object s, RoutedEventArgs e)
    {
        fbRating = int.Parse((string)((System.Windows.Controls.Button)s).Tag);
        var on = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)); var off = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        foreach (var b in FbStars.Children.OfType<System.Windows.Controls.Button>()) b.Foreground = int.Parse((string)b.Tag) <= fbRating ? on : off;
    }

    async void FbSend_Click(object s, RoutedEventArgs e)
    {
        var reasons = new List<string>();
        foreach (var (box, code) in new[] { (FbR1, "slow"), (FbR2, "broken"), (FbR3, "missing"), (FbR4, "hard"), (FbR5, "once") })
            if (box.IsChecked == true) reasons.Add(code);
        string comment = FbText.Text.Trim(); if (comment.Length > 500) comment = comment[..500];
        if (fbRating > 0 || reasons.Count > 0 || comment.Length > 0)
        {
            FbSendBtn.IsEnabled = false; FbSkipBtn.IsEnabled = false; FbSendBtn.Content = "Sending…";
            await PostFeedback(reasons, fbRating, comment);   // never throws; gives up after 6 seconds
        }
        await Go(PageDone); PlayTick(true);
    }

    async Task PostFeedback(List<string> reasons, int rating, string comment)
    {
        try
        {
            var body = System.Text.Json.JsonSerializer.Serialize(new
            {
                id = Guid.NewGuid().ToString("N"),
                version = fbVersion,
                windows = Environment.OSVersion.Version.ToString(),
                rating,
                reasons,
                comment
            });
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync(FeedbackUrl, content);
        }
        catch { /* feedback is optional: no internet or a server problem must never stop the uninstall */ }
    }

    async void FbSkip_Click(object s, RoutedEventArgs e) { await Go(PageDone); PlayTick(true); }

    // ---------------------------------------------------------------- done page
    void SetDone(bool ok, string head, string text)
    {
        DoneHead.Text = head; DoneText.Text = text;
        LaunchBtn.Visibility = ok && mode == Mode.Install ? Visibility.Visible : Visibility.Collapsed;
        TickPath.Data = Geometry.Parse(ok ? "M 30,54 L 46,70 L 76,34" : "M 36,36 L 68,68 M 68,36 L 36,68");
        TickPath.Stroke = new SolidColorBrush(ok ? Color.FromRgb(0x22, 0xD3, 0xEE) : Color.FromRgb(0xFB, 0x71, 0x85));
        TickRing.Stroke = ok ? (Brush)FindResource("AccentGrad") : (Brush)FindResource("DangerGrad");
    }

    void PlayTick(bool ok)
    {
        var st = new ScaleTransform(.4, .4); TickRing.RenderTransform = st;
        var pop = new DoubleAnimation(.4, 1, TimeSpan.FromMilliseconds(520)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = .6 } };
        st.BeginAnimation(ScaleTransform.ScaleXProperty, pop); st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        TickPath.StrokeDashOffset = 14;   // hidden until the animation draws it
        TickPath.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(250), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    async Task WaitShown(double v, int maxMs)
    {
        var sw = Stopwatch.StartNew();
        while (shown < v && sw.ElapsedMilliseconds < maxMs) await Task.Delay(30);
    }

    static long DirSize(string d)
    {
        long n = 0;
        try { foreach (var f in new DirectoryInfo(d).EnumerateFiles("*", SearchOption.AllDirectories)) { try { n += f.Length; } catch { } } } catch { }
        return n;
    }

    // ---------------------------------------------------------------- --shot <dir>: PNG of every page (the GitHub workflow uploads them)
    async Task RunShots(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            await Task.Delay(2600); Snap(dir, "1-start");
            RefreshSpace(); await Go(PageCustom); await Task.Delay(800); Snap(dir, "2-advanced");
            target = 63; shown = 63; lastPct = -1; speedTarget = 3.2; ProgLabel.Text = "Installing Move It"; StatusTxt.Text = "Copying Move It…"; DetailTxt.Text = "154 MB of 245 MB";
            progressVisible = true; await Go(PageProgress); await Task.Delay(1100); Snap(dir, "3-progress");
            progressVisible = false; speedTarget = 1.4; SetDone(true, "Move It is ready", "Installed. Open it now and send your first file.");
            await Go(PageDone); PlayTick(true); await Task.Delay(1300); Snap(dir, "4-done");
            mode = Mode.Uninstall; SetUninstallChrome(true); await Go(PageUConfirm); await Task.Delay(700); Snap(dir, "5-uninstall");
            // the page people see when Move It is already installed
            mode = Mode.Install; SetUninstallChrome(false); StartTitle.Text = "Update Move It"; InstallBtn.Content = "Update"; InstalledRow.Visibility = Visibility.Visible;
            await Go(PageStart); await Task.Delay(700); Snap(dir, "6-already-installed");
        }
        catch (Exception ex) { try { File.WriteAllText(Path.Combine(dir, "error.txt"), ex.ToString()); } catch { } }
        forceClose = true; Application.Current.Shutdown();
    }

    void Snap(string dir, string name)
    {
        Root.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Root.ActualWidth, (int)Root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(Root);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(dir, name + ".png")); enc.Save(fs);
    }
}
