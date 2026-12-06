using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace MoveIt;

// Keeps Move It small on weak PCs (2 GB RAM): a few seconds after the window goes to the background (or is minimised) and no transfer is running,
// the .NET memory is tidied once and the unused pages are handed back to Windows. Nothing runs while the window is in front.
// (The pages come back by themselves, only when they are needed again.)
static class Lean
{
    public static Func<bool>? Busy;   // true while a transfer is running: then nothing is trimmed
    static Timer? t;

    [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    public static void Schedule()
    {
        Cancel();
        t = new Timer(_ =>
        {
            try
            {
                if (Busy?.Invoke() == true) return;
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        }, null, TimeSpan.FromSeconds(8), Timeout.InfiniteTimeSpan);
    }

    public static void Cancel() { try { t?.Dispose(); } catch { } t = null; }
}
