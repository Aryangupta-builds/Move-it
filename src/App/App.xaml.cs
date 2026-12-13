using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
namespace MoveIt;

public partial class App : Application
{
    MainWindow? w;
    static Mutex? single;   // held for the whole run: a second launch finds it and just brings the first window forward
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string? cls, string title);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);

    static readonly string LogPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "crash.log");

    // Writes the error to %LOCALAPPDATA%\MoveIt\crash.log (a WinUI app that fails at start-up otherwise closes silently)
    static void Log(string where, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}\r\n{ex}\r\n\r\n");
        }
        catch { }
    }

    static void Fail(string where, Exception ex)
    {
        Log(where, ex);
        try { MessageBoxW(IntPtr.Zero, $"Move It could not start.\n\n{where}\n{ex.GetType().Name}: {ex.Message}\n\nDetails: {LogPath}", "Move It", 0x10); } catch { }
    }

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Log("UnobservedTaskException", e.Exception);
        UnhandledException += (_, e) => Log("Application.UnhandledException", e.Exception);
        // "Share with MOVE IT" starts one process per selected item: hand over before the XAML is loaded
        if (Environment.GetCommandLineArgs().Contains(ShellShare.ShareSwitch)) ClaimOrHandOff();
        try { InitializeComponent(); }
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
                var all = await SelfTest.RunAll(limit.Token);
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

    // The first process keeps the lock and listens for the others. A later one passes its paths on, shows the first window and ends here.
    static void ClaimOrHandOff()
    {
        if (single != null) return;   // already claimed by this process
        single = new Mutex(true, @"Local\MoveIt.SingleInstance", out bool first);
        if (first) { ShellShare.Listen(); return; }
        var args = Environment.GetCommandLineArgs();
        var paths = ShellShare.Paths(args);
        bool share = args.Contains(ShellShare.ShareSwitch);
        if (paths.Length > 0 || share) ShellShare.Forward(paths, share, ShellShare.Mode(args));   // the running window takes the files
        var h = FindWindowW(null, "MoveIt");
        if (h != IntPtr.Zero) { ShowWindow(h, 9); SetForegroundWindow(h); }   // 9 = SW_RESTORE
        Environment.Exit(0);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // before the single-instance check: the self-check must also run while Move It is already open
        if (Environment.GetCommandLineArgs().Contains("--selftest")) Environment.Exit(RunSelfTest());

        ClaimOrHandOff();
        var shared = ShellShare.Paths(Environment.GetCommandLineArgs());   // files chosen in File Explorer
        bool shareLink = Environment.GetCommandLineArgs().Contains(ShellShare.ShareSwitch);
        Toasts.Init();
        try { w = new MainWindow(); if (!(Environment.GetCommandLineArgs().Contains("--startup") && w.StartHiddenOk)) w.Activate(); }   // Windows startup with the tray on: stay in the tray, no window
        catch (Exception ex) { Fail("Main window failed to open", ex); Environment.Exit(1); }
        if (w != null)
        {
            if (shareLink) w.QueueShare(shared, ShellShare.Mode(Environment.GetCommandLineArgs()));
            else if (shared.Length > 0) w.QueueShared(shared);
            ShellShare.Attach(w);
        }
        // folders set to "sort in the background" start watching again. Done after the window is up and off the UI thread (a folder on a sleeping disk or a lost network drive must not delay the first screen)
        _ = Task.Run(() => { try { FolderAuto.StartAll(); } catch { } });
    }
}
