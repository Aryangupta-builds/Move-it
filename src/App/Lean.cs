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
    static Timer? t, t2;

    // true on a PC with about 4 GB of RAM or less: the decorative effects switch to their calm, cheap form there (see AuroraBg, ParticleFlow, AutoUpdates)
    public static readonly bool LowRam = DetectLowRam();

    [StructLayout(LayoutKind.Sequential)]
    struct MemStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtVirtual; }
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx(ref MemStatus m);

    static bool DetectLowRam()
    {
        try
        {
            var m = new MemStatus { Length = (uint)Marshal.SizeOf<MemStatus>() };
            return GlobalMemoryStatusEx(ref m) && m.TotalPhys > 0 && m.TotalPhys <= 4500UL * 1024 * 1024;   // a "4 GB" PC reports a little less than 4096 MB
        }
        catch { return false; }
    }

    [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    static void Trim()
    {
        try
        {
            if (Busy?.Invoke() == true) return;
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            using var me = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(me.Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    public static void Schedule()
    {
        Cancel();
        t = new Timer(_ => Trim(), null, TimeSpan.FromSeconds(8), Timeout.InfiniteTimeSpan);
        // a second pass later: after the first one, Windows and .NET have let go of more pages (on a 2 GB PC every MB counts)
        if (LowRam) t2 = new Timer(_ => Trim(), null, TimeSpan.FromSeconds(90), Timeout.InfiniteTimeSpan);
    }

    public static void Cancel() { try { t?.Dispose(); } catch { } t = null; try { t2?.Dispose(); } catch { } t2 = null; }
}
