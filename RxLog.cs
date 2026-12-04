using System.Text;

namespace MoveIt;

// Debug log for the "phone sends by QR, the laptop shows only the orb" problem.
// OFF by default. Turn on: set the environment variable MOVEIT_RX_LOG=1, then start MOVE IT again.
// File: %LOCALAPPDATA%\MoveIt\rx-log.txt (one line per event, at most 2 lines per second per place; the file is cut at about 1 MB).
public static class RxLog
{
    static readonly bool On = Environment.GetEnvironmentVariable("MOVEIT_RX_LOG") == "1";
    static readonly object gate = new();
    static readonly Dictionary<string, long> last = new();
    static readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "rx-log.txt");

    public static void Write(string where, string msg, bool force = false)
    {
        if (!On) return;
        try
        {
            lock (gate)
            {
                long now = Environment.TickCount64;
                if (!force && last.TryGetValue(where, out var t) && now - t < 500) return;
                last[where] = now;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} [{where}] t{Environment.CurrentManagedThreadId} {msg}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch { }
    }
}
