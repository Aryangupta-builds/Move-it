using System.Runtime.CompilerServices;
namespace MoveIt;

// Start-up trace: %LOCALAPPDATA%\MoveIt\startup.log
// The very first line is written by the module initializer, i.e. before App or Main run. So the log tells exactly how far a start got:
//   no line at all            -> Windows never ran our code (blocked by Smart App Control / antivirus, or the .NET / Windows App runtime files are missing)
//   "module loaded" only      -> the XAML / WinUI runtime failed before App() (see crash.log and the Windows Event Viewer)
//   ... up to "window shown"  -> the app is fine
static class Boot
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt");
    public static string TracePath => Path.Combine(Dir, "startup.log");

    [ModuleInitializer]
    internal static void Init()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var fi = new FileInfo(TracePath);
            if (fi.Exists && fi.Length > 256 * 1024) fi.Delete();   // never grows without limit
        }
        catch { }
        Write("---- module loaded: " + Environment.ProcessPath + "  args: " + string.Join(" ", Environment.GetCommandLineArgs().Skip(1)));
    }

    public static void Write(string msg)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(TracePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] pid {Environment.ProcessId}  {msg}\r\n");
        }
        catch { }
    }
}
