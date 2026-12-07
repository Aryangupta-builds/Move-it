using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MoveIt;

// TURBO MODE for the laptop while files are moving: the PC does not go to sleep, the timer ticks every 1 ms
// (faster network wake-ups) and MOVE IT runs a little above normal priority. Everything is undone when the last user calls Off().
public static class Turbo
{
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
    const uint Continuous = 0x80000000, SystemRequired = 0x00000001;

    static readonly object gate = new();
    static volatile int users;
    static ProcessPriorityClass? oldPriority;
    static bool timerBegun;

    public static void On()
    {
        lock (gate)
        {
            if (users++ > 0) return;
            bool boost = Adaptive.PriorityBoostAllowed();   // not on Efficiency mode, battery saver, a low battery or a throttled CPU
            if (boost) { try { timeBeginPeriod(1); timerBegun = true; } catch { } }
            try
            {
                using var p = Process.GetCurrentProcess();
                oldPriority = p.PriorityClass;
                if (boost && oldPriority == ProcessPriorityClass.Normal) p.PriorityClass = ProcessPriorityClass.AboveNormal;
            }
            catch { oldPriority = null; }
            // the sleep block belongs to the thread that sets it, so one long-lived thread keeps it alive
            var t = new Thread(() =>
            {
                try { while (users > 0) { SetThreadExecutionState(Continuous | SystemRequired); Thread.Sleep(4000); } SetThreadExecutionState(Continuous); } catch { }
            }) { IsBackground = true };
            t.Start();
        }
    }

    public static void Off()
    {
        lock (gate)
        {
            if (users <= 0) return;
            if (--users > 0) return;
            if (timerBegun) { timerBegun = false; try { timeEndPeriod(1); } catch { } }   // only undone when it was started
            try
            {
                if (oldPriority == ProcessPriorityClass.Normal) { using var p = Process.GetCurrentProcess(); p.PriorityClass = ProcessPriorityClass.Normal; }
            }
            catch { }
            oldPriority = null;
        }
    }
}
