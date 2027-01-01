using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
namespace MoveIt;

public partial class App : Application
{
    MainWindow? w;
    static Mutex? single;   // held for the whole run: a second launch finds it and just brings the first window forward
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);

    static readonly string LogPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "crash.log");
    static bool smoke;   // "--smoketest": open the real window, check it, exit. No message boxes (a CI machine has nobody to click them).
    static bool quiet;   // no message boxes at all: --smoketest, --selftest, or a process nobody can click (service / scheduled task)

    // Writes the error to %LOCALAPPDATA%\MoveIt\crash.log (a WinUI app that fails at start-up otherwise closes silently)
    internal static void Log(string where, Exception? ex)
    {
        Boot.Write("ERROR " + where + ": " + ex?.GetType().Name + ": " + ex?.Message);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}\r\n{ex}\r\n\r\n");
        }
        catch { }
    }

    // A box the person can see. Nothing in start-up may end the program without saying why.
    static void Say(string text, uint icon = 0x10)
    {
        Boot.Write("SAID: " + text.Replace("\r", " ").Replace("\n", " "));   // always in startup.log first, whether or not a box can be shown
        if (quiet || !Environment.UserInteractive) return;
        try { MessageBoxW(IntPtr.Zero, text, "Move It", icon); } catch { }
    }

    static void Fail(string where, Exception ex)
    {
        Log(where, ex);
        Say($"Move It could not start.\n\n{where}\n{ex.GetType().Name}: {ex.Message}\n\nDetails: {LogPath}\nStart-up trace: {Boot.TracePath}");
    }

    public App()
    {
        smoke = Environment.GetCommandLineArgs().Contains("--smoketest");
        quiet = smoke || Environment.GetCommandLineArgs().Contains("--selftest");
        Boot.Write("App() constructor");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log("AppDomain.UnhandledException", e.ExceptionObject as Exception);
            if (e.IsTerminating && e.ExceptionObject is Exception ux) Say($"Move It stopped because of an error.\n\n{ux.GetType().Name}: {ux.Message}\n\nDetails: {LogPath}");
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log("UnobservedTaskException", e.Exception); e.SetObserved(); };
        UnhandledException += (_, e) =>
        {
            Log("Application.UnhandledException", e.Exception);
            // a stray error on the UI thread (a progress update for a control that is already gone, a late callback) must not end a running transfer:
            // keep going and leave the details in the log. Only memory / corruption errors still stop the app.
            if (e.Exception is not (OutOfMemoryException or AccessViolationException or System.Runtime.InteropServices.SEHException)) { e.Handled = true; return; }
            Say($"Move It stopped because of an error.\n\n{e.Exception?.GetType().Name}: {e.Message}\n\nDetails: {LogPath}");
        };
        // "Share with MOVE IT" starts one process per selected item: hand over before the XAML is loaded
        if (Environment.GetCommandLineArgs().Contains(ShellShare.ShareSwitch) || Environment.GetCommandLineArgs().Contains(ShellShare.OrganizeSwitch) || Environment.GetCommandLineArgs().Contains(ShellShare.SyncSwitch)) ClaimOrHandOff();
        try { InitializeComponent(); Boot.Write("App.xaml loaded"); }
        catch (Exception ex) { Fail("App.xaml failed to load", ex); throw; }
    }

    // "MoveIt.exe --selftest": no window. Exit code 0 = all passed, 1 = a check failed, 2 = the checks could not run.
    // This is a WinExe: a script must wait for it (PowerShell: Start-Process -Wait -PassThru) to get the output and exit code.
    static int RunSelfTest()
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var results = Task.Run(async () =>
            {
                var all = await SelfTest.RunAll(limit.Token, includeInternal: true);
                all.AddRange(await SelfTest.RunProtocol(limit.Token));
                return all;
            }).GetAwaiter().GetResult();
            Console.WriteLine(SelfTest.Format(results));
            return results.Count > 0 && results.All(r => r.Ok) ? 0 : 1;
        }
        catch (Exception ex)
        {
            Log("--selftest", ex);
            Console.Error.WriteLine(ex);
            return 2;
        }
    }

    // "MoveIt.exe --smoketest": builds the REAL main window exactly like a normal start, waits until it is on screen and laid out,
    // then writes %LOCALAPPDATA%\MoveIt\smoke.txt and ends. Exit code 0 = the window opened, 1 = it did not become visible,
    // 2 = it threw while opening, 3 = it hung. This is what answers "does the exe even start?" without a person clicking it.
    void RunSmokeTest()
    {
        string result = Path.Combine(Boot.Dir, "smoke.txt");
        int done = 0;   // the 90 s timeout (thread pool) and the 8 s tick (UI thread) race to finish: only the first one may write the result and exit
        void Finish(int code, string msg)
        {
            if (Interlocked.Exchange(ref done, 1) != 0) return;
            Boot.Write("smoketest: " + msg);
            try { File.WriteAllText(result, (code == 0 ? "OK " : "FAIL ") + msg + "\r\n"); } catch { }
            Environment.Exit(code);
        }
        try { File.Delete(result); } catch { }
        _ = Task.Run(async () => { await Task.Delay(90_000); Finish(3, "the window did not finish opening within 90 seconds"); });
        try
        {
            Toasts.Init();
            w = new MainWindow();
            bool loaded = false;
            if (w.Content is FrameworkElement root) root.Loaded += (_, _) => { loaded = true; Boot.Write("smoketest: content loaded"); };
            w.Activate();
            var t = w.DispatcherQueue.CreateTimer();
            t.Interval = TimeSpan.FromSeconds(8);
            t.IsRepeating = false;
            t.Tick += (_, _) =>
            {
                bool visible = false;
                try { visible = w!.AppWindow.IsVisible; } catch { }
                if (loaded && visible) Finish(0, "main window opened and is visible");
                else Finish(1, $"window not ready after 8 s (content loaded: {loaded}, visible: {visible})");
            };
            t.Start();
        }
        catch (Exception ex) { Log("--smoketest", ex); Finish(2, ex.GetType().Name + ": " + ex.Message); }
    }

    // The first process keeps the lock and listens for the others. A later one passes its paths on, shows the first window and ends here.
    static void ClaimOrHandOff()
    {
        if (single != null) return;   // already claimed by this process
        bool first;
        try { single = new Mutex(true, @"Local\MoveIt.SingleInstance", out first); }
        catch (UnauthorizedAccessException ex)
        {
            // the running copy was started "as administrator" and this normal start is not allowed to open its lock (or the other way round)
            Log("single-instance lock: access denied", ex);
            Say("Move It is already running, but it was started with different permissions (for example \"Run as administrator\"), so this start cannot take it over.\n\nClose the running Move It first: Task Manager > Details > MoveIt.exe > End task. Then start it again.", 0x40);
            Environment.Exit(0); return;
        }
        catch (Exception ex) { Log("single-instance lock failed, starting anyway", ex); first = true; }   // the lock must never be the reason the app does not open
        if (first) { Boot.Write("this is the first instance"); ShellShare.Listen(); return; }

        Boot.Write("another Move It already holds the single-instance lock: handing over and ending this start");
        var args = Environment.GetCommandLineArgs();
        var paths = ShellShare.Paths(args).Concat(ShellShare.Injected).ToArray();
        bool share = args.Contains(ShellShare.ShareSwitch);
        // The running Move It takes the files and brings its own window forward (also from the tray). It is asked over the pipe, not by looking for
        // a window titled "MoveIt": a window hidden in the tray, or one that is still being built, is not found that way.
        bool reached = paths.Length > 0 || share || args.Contains(ShellShare.SyncSwitch) ? ShellShare.Forward(paths, share, ShellShare.Mode(args), ShellShare.SyncDeclared(args)) : ShellShare.Wake();
        if (reached) { if (ShareTargetIntake.Skipped > 0) Say(ShareTargetIntake.Skipped + " shared item(s) are not files or folders on this PC (for example cloud-only items), so Move It cannot send them.", 0x40); Environment.Exit(0); return; }
        // a copy is running but does not answer: before this fix the start ended here without a word, which looks like "the exe does nothing"
        Say("Move It is already running, but it did not answer (it may be stuck, or it is still starting).\n\nOpen Task Manager > Details, end every MoveIt.exe, then start Move It again.", 0x40);
        Environment.Exit(0);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Boot.Write("OnLaunched");
        try
        {
            // before the single-instance check: the self-check must also run while Move It is already open
            if (Environment.GetCommandLineArgs().Contains("--selftest")) Environment.Exit(RunSelfTest());
            if (smoke) { RunSmokeTest(); return; }

            ShellShare.Injected = ShareTargetIntake.Read();   // Store edition: files from the Windows Share sheet (empty otherwise)
            ClaimOrHandOff();
            var shared = ShellShare.Paths(Environment.GetCommandLineArgs()).Concat(ShellShare.Injected).ToArray();   // files chosen in File Explorer
            bool shareLink = Environment.GetCommandLineArgs().Contains(ShellShare.ShareSwitch);
            bool organize = ShellShare.Mode(Environment.GetCommandLineArgs()) == "organize";
            bool syncFolders = ShellShare.Mode(Environment.GetCommandLineArgs()) == "sync";
            Boot.Write("Toasts.Init");
            Toasts.Init();
            Boot.Write("creating the main window");
            try { w = new MainWindow(); if (!(StartupActivation.Detect(Environment.GetCommandLineArgs()) && w.StartHiddenOk)) w.Activate(); }   // Windows startup with the tray on: stay in the tray, no window
            catch (Exception ex) { Fail("Main window failed to open", ex); Environment.Exit(1); }
            if (w != null)
            {
                Boot.Write("window shown");
                if (shareLink) w.QueueShare(shared, ShellShare.Mode(Environment.GetCommandLineArgs()));
                else if (syncFolders) w.QueueSync(shared.Where(Directory.Exists).ToArray(), ShellShare.SyncDeclared(Environment.GetCommandLineArgs()));
                else if (organize) w.QueueOrganize(shared);
                else if (shared.Length > 0) w.QueueShared(shared);
                if (ShareTargetIntake.Skipped > 0) w.TellShareSkipped(ShareTargetIntake.Skipped);
                ShellShare.Attach(w);
            }
            // folders set to "sort in the background" start watching again. Done after the window is up and off the UI thread (a folder on a sleeping disk or a lost network drive must not delay the first screen)
            _ = Task.Run(() => { try { FolderAuto.StartAll(); } catch { } try { SyncGroupRunner.StartAll(); } catch { } });
        }
        catch (Exception ex)
        {
            // anything else that goes wrong while starting: say it, never vanish
            Fail("Start-up failed", ex);
            Environment.Exit(1);
        }
    }
}
