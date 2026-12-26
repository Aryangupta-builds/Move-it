using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MoveIt;

// Makes a local port reachable from the internet through a Cloudflare "quick tunnel" (cloudflared). No account, works behind CGNAT.
// Traffic is relayed, nothing is stored. DECISION 3.3 = Option 1 (built-in tunnel).
// cloudflared.exe is NOT in the repo: the Windows build workflow downloads it into Companion\cloudflared.exe (see MOVE_IT_CONTINUATION_PROMPT.md, "Build step").
// If the file is missing, Start() returns false and the UI says so plainly (no fake link).
public enum TunnelState { Idle, Starting, Connected, Lost, Failed, Stopped }

public sealed class QuickTunnel : IDisposable
{
    // Phase 7: what the tunnel is doing right now, so the screens show the real state (no guessing from the link text)
    public TunnelState State { get; private set; } = TunnelState.Idle;
    public bool Confirmed { get; private set; }      // cloudflared itself said "Registered tunnel connection" (otherwise the address was handed out after the 12 s wait)
    public DateTime? ReadyUtc { get; private set; }  // when the public address was handed out
    public Action<string>? Lost;                     // the tunnel stopped AFTER it was ready (the public link no longer works). If not set, Failed is called as before
    volatile bool disposed;
    public string Url { get; private set; } = "";   // https://something.trycloudflare.com (no trailing slash)
    public Action<string>? Ready;                   // the public address is known
    public Action<string>? Failed;                  // could not start, or it stopped by itself (text for the person)

    Process? p;
    int done;   // 1 once Ready or Failed was raised for the start-up

    public static string? ExePath()
    {
        foreach (var rel in new[] { Path.Combine("Companion", "cloudflared.exe"), "cloudflared.exe" })
        { var f = Path.Combine(AppContext.BaseDirectory, rel); if (File.Exists(f)) return f; }
        if (!StoreEdition.IsStore && File.Exists(OnDemandBinaries.CloudflaredPath)) return OnDemandBinaries.CloudflaredPath;   // direct build: downloaded once (OnDemandBinaries.cs), still hash-checked before every start
        return null;
    }

    // Phase 13: available = this edition allows it AND the shipped file is there AND it is the pinned file (GlobalLinkSupport). Only that copy is ever started, nothing is downloaded.
    public static bool Available => GlobalLinkSupport.Check(out _) == GlobalLinkStatus.Ready;
    public static string UnavailableReason { get { var st = GlobalLinkSupport.Check(out _); return GlobalLinkSupport.Reason(st); } }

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
        // the file is hashed again right before it starts (it may have changed since the screen checked it)
        if (GlobalLinkSupport.Check(out var exe, force: true) != GlobalLinkStatus.Ready || exe == null) return false;
        State = TunnelState.Starting;
        KillStale();
        var psi = new ProcessStartInfo(exe, $"tunnel --no-autoupdate --protocol http2 --edge-ip-version 4 --url http://127.0.0.1:{localPort}")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        // a quick tunnel never uses an account: no tunnel token, certificate or settings handed down from this person's environment (TUNNEL_*) can reach it
        foreach (var k in psi.Environment.Keys.ToList()) if (k.StartsWith("TUNNEL_", StringComparison.OrdinalIgnoreCase)) psi.Environment.Remove(k);
        p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        // "api.trycloudflare.com" is the address cloudflared asks for a tunnel (it appears in its error lines); it is never the share address
        var rx = new Regex(@"https://(?!api\.)[a-z0-9-]+\.trycloudflare\.com", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // cloudflared prints the address a few seconds BEFORE the tunnel works (a QR scanned at once gives Cloudflare error 1033 or "expired").
        // So the address is given out when it says "Registered tunnel connection", or after 12 s at the latest.
        var reg = new Regex("Registered tunnel connection", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        int seen = 0;
        void RaiseReady() { if (Url != "" && !disposed && Interlocked.Exchange(ref done, 1) == 0) _ = System.Threading.Tasks.Task.Delay(2500).ContinueWith(_ => { if (disposed) return; State = TunnelState.Connected; ReadyUtc = DateTime.UtcNow; Ready?.Invoke(Url); }); /* give the new address time to reach DNS */ }
        DataReceivedEventHandler onLine = (_, e) =>
        {
            if (e.Data == null) return;
            var m = rx.Match(e.Data);
            if (m.Success && Interlocked.Exchange(ref seen, 1) == 0)
            {
                Url = m.Value.TrimEnd('/');
                _ = Task.Run(async () => { await Task.Delay(6000); RaiseReady(); });
            }
            if (Url != "" && reg.IsMatch(e.Data)) { Confirmed = true; RaiseReady(); }
        };
        p.ErrorDataReceived += onLine; p.OutputDataReceived += onLine;
        p.Exited += (_, _) =>
        {
            if (disposed) return;   // closed on purpose (Stop sharing, Cancel): nothing to report
            if (Interlocked.Exchange(ref done, 1) == 0) { State = TunnelState.Failed; Failed?.Invoke("The tunnel program stopped before it gave a link. Check your internet and try again."); }
            else if (Url != "")
            {
                State = TunnelState.Lost;
                const string msg = "The internet link stopped working (the tunnel program ended).";
                if (Lost != null) Lost(msg); else Failed?.Invoke(msg);
            }
        };
        try { p.Start(); p.BeginErrorReadLine(); p.BeginOutputReadLine(); }
        catch (Exception ex) { Interlocked.Exchange(ref done, 1); State = TunnelState.Failed; Failed?.Invoke("Could not start the tunnel: " + ex.Message); return true; }
        _ = Task.Run(async () => { await Task.Delay(30000); if (!disposed && Interlocked.Exchange(ref done, 1) == 0) { State = TunnelState.Failed; Failed?.Invoke("No answer from the tunnel after 30 seconds. Check your internet and try again."); Dispose(); } });
        return true;
    }

    public void Dispose()
    {
        disposed = true;
        if (State == TunnelState.Starting || State == TunnelState.Connected) State = TunnelState.Stopped;
        var x = p; p = null;
        try { if (x != null && !x.HasExited) x.Kill(true); } catch { }
        try { x?.Dispose(); } catch { }
    }
}
