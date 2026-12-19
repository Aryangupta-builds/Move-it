using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
namespace MoveItSetup;

// Start-up of the setup window. Before: StartupUri opened the window, and any error while opening it ended the program without a word
// (the person saw the window flash and vanish). Now:
//   * every step is written to %TEMP%\MoveIt-Setup.log (the first line comes from a module initializer, before anything else runs)
//   * every error is shown in a box
//   * if the window cannot be created, it is created again in SAFE MODE (no transparent window, no blur / glow effects)
//   * if the last start never finished (the process died while drawing), this start goes straight to safe mode
//   * "MOVE-IT-Setup.exe --safe" forces safe mode, "--smoketest" opens the window, checks it and exits (exit code 0 = ok)
public partial class App : Application
{
    public static bool Safe;
    static bool smoke;
    static string Tmp => Path.GetTempPath();
    public static string LogPath => Path.Combine(Tmp, "MoveIt-Setup.log");
    static string Marker => Path.Combine(Tmp, "MoveIt-Setup.starting");
    static string SmokePath => Path.Combine(Tmp, "MoveIt-Setup.smoke.txt");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);

    [ModuleInitializer]
    internal static void Init()
    {
        try { var fi = new FileInfo(LogPath); if (fi.Exists && fi.Length > 200 * 1024) fi.Delete(); } catch { }
        Log("---- module loaded: " + Environment.ProcessPath + "  args: " + string.Join(" ", Environment.GetCommandLineArgs().Skip(1)));
    }

    public static void Log(string msg, Exception? ex = null)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] pid {Environment.ProcessId}  {msg}{(ex == null ? "" : "\r\n" + ex)}\r\n"); } catch { }
    }

    static void Say(string text)
    {
        Log("SAID: " + text.Replace("\r", " ").Replace("\n", " "));
        if (smoke) return;
        try { MessageBoxW(IntPtr.Zero, text + "\n\nDetails: " + LogPath, "Move It Setup", 0x10); } catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool Has(string a) => e.Args.Any(x => x.Equals(a, StringComparison.OrdinalIgnoreCase));
        smoke = Has("--smoketest");
        Log("OnStartup");
        DispatcherUnhandledException += (_, a) => { Log("DispatcherUnhandledException", a.Exception); Say("Move It Setup stopped because of an error.\n\n" + a.Exception.GetType().Name + ": " + a.Exception.Message); a.Handled = true; Shutdown(1); };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => { Log("AppDomain.UnhandledException", a.ExceptionObject as Exception); if (a.IsTerminating) Say("Move It Setup stopped because of an error.\n\n" + (a.ExceptionObject as Exception)?.Message); };
        TaskScheduler.UnobservedTaskException += (_, a) => Log("UnobservedTaskException", a.Exception);

        bool testRun = smoke || Has("--shot");
        try { if (!testRun && File.Exists(Marker)) { Safe = true; Log("the previous start did not finish: SAFE MODE"); } } catch { }
        if (Has("--safe")) Safe = true;
        if (smoke) _ = Task.Run(async () => { await Task.Delay(90_000); Finish(3, "the window did not finish opening within 90 seconds"); });

        MoveItSetup.MainWindow? win = null;
        for (int attempt = 0; attempt < 2 && win == null; attempt++)
        {
            try
            {
                if (attempt == 1) { Safe = true; MoveItSetup.MainWindow.Lite = true; Log("second try in SAFE MODE"); }
                Log("creating the window (safe mode: " + Safe + ")");
                win = new MoveItSetup.MainWindow();
            }
            catch (Exception ex) { Log("window creation failed (try " + (attempt + 1) + ")", ex); if (attempt == 1) Say("Move It Setup could not open its window.\n\n" + ex.GetType().Name + ": " + ex.Message); }
        }
        if (win == null) { if (smoke) Finish(2, "window creation failed"); else Shutdown(1); return; }

        this.MainWindow = win;
        if (!testRun) { try { File.WriteAllText(Marker, DateTime.Now.ToString("o")); } catch { } }   // removed again on a normal exit: if it is still there next time, this start died
        win.Show();
        Log("window shown");
        if (smoke)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            t.Tick += (_, _) => { t.Stop(); if (win.IsLoaded && win.IsVisible && win.ActualWidth > 0) Finish(0, "setup window opened and is visible (safe mode: " + Safe + ")"); else Finish(1, "window not ready after 5 s"); };
            t.Start();
        }
    }

    static void Finish(int code, string msg)
    {
        Log("smoketest: " + msg);
        try { File.WriteAllText(SmokePath, (code == 0 ? "OK " : "FAIL ") + msg + "\r\n"); } catch { }
        Environment.Exit(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { File.Delete(Marker); } catch { }
        Log("exit " + e.ApplicationExitCode);
        base.OnExit(e);
    }
}
