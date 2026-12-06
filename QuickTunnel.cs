using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MoveIt;

// Makes a local port reachable from the internet through a Cloudflare "quick tunnel" (cloudflared). No account, works behind CGNAT.
// Traffic is relayed, nothing is stored. DECISION 3.3 = Option 1 (built-in tunnel).
// cloudflared.exe is NOT in the repo: the Windows build workflow downloads it into Companion\cloudflared.exe (see MOVE_IT_CONTINUATION_PROMPT.md, "Build step").
// If the file is missing, Start() returns false and the UI says so plainly (no fake link).
// Written, NOT compiled, NOT tested with the real cloudflared.
public sealed class QuickTunnel : IDisposable
{
    public string Url { get; private set; } = "";   // https://something.trycloudflare.com (no trailing slash)
    public Action<string>? Ready;                   // the public address is known
    public Action<string>? Failed;                  // could not start, or it stopped by itself (text for the person)

    Process? p;
    int done;   // 1 once Ready or Failed was raised for the start-up

    public static string? ExePath()
    {
        foreach (var rel in new[] { Path.Combine("Companion", "cloudflared.exe"), "cloudflared.exe" })
        { var f = Path.Combine(AppContext.BaseDirectory, rel); if (File.Exists(f)) return f; }
        return null;
    }

    public static bool Available => ExePath() != null;

    // a cloudflared left over from a crash of an earlier MOVE IT run (same file path only) is closed, so no old link stays alive
    public static void KillStale()
    {
        try
        {
            var mine = ExePath(); if (mine == null) return;
            foreach (var pr in Process.GetProcessesByName("cloudflared"))
            {
                try { if (string.Equals(pr.MainModule?.FileName, mine, StringComparison.OrdinalIgnoreCase)) pr.Kill(true); } catch { }
                finally { pr.Dispose(); }
            }
        }
        catch { }
    }

    public bool Start(int localPort)
    {
        var exe = ExePath(); if (exe == null) return false;
        KillStale();
        var psi = new ProcessStartInfo(exe, $"tunnel --no-autoupdate --url http://127.0.0.1:{localPort}")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var rx = new Regex(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // cloudflared prints the address a few seconds BEFORE the tunnel works (a QR scanned at once gives Cloudflare error 1033 or "expired").
        // So the address is given out when it says "Registered tunnel connection", or after 12 s at the latest.
        var reg = new Regex("Registered tunnel connection", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        int seen = 0;
        void RaiseReady() { if (Url != "" && Interlocked.Exchange(ref done, 1) == 0) Ready?.Invoke(Url); }
        DataReceivedEventHandler onLine = (_, e) =>
        {
            if (e.Data == null) return;
            var m = rx.Match(e.Data);
            if (m.Success && Interlocked.Exchange(ref seen, 1) == 0)
            {
                Url = m.Value.TrimEnd('/');
                _ = Task.Run(async () => { await Task.Delay(12000); RaiseReady(); });
            }
            if (Url != "" && reg.IsMatch(e.Data)) RaiseReady();
        };
        p.ErrorDataReceived += onLine; p.OutputDataReceived += onLine;
        p.Exited += (_, _) => { if (Interlocked.Exchange(ref done, 1) == 0) Failed?.Invoke("The tunnel program stopped before it gave a link. Check your internet and try again."); else if (Url != "") Failed?.Invoke("The internet link stopped working."); };
        try { p.Start(); p.BeginErrorReadLine(); p.BeginOutputReadLine(); }
        catch (Exception ex) { Interlocked.Exchange(ref done, 1); Failed?.Invoke("Could not start the tunnel: " + ex.Message); return true; }
        _ = Task.Run(async () => { await Task.Delay(30000); if (Interlocked.Exchange(ref done, 1) == 0) { Failed?.Invoke("No answer from the tunnel after 30 seconds. Check your internet and try again."); Dispose(); } });
        return true;
    }

    public void Dispose()
    {
        var x = p; p = null;
        try { if (x != null && !x.HasExited) x.Kill(true); } catch { }
        try { x?.Dispose(); } catch { }
    }
}
