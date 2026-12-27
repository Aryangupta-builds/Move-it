using Microsoft.UI.Xaml;

namespace MoveIt;

// "Share globally" in the direct build: ask once, download the pinned tunnel program, then carry on. Read through for errors, NOT yet compiled (WinUI builds only on Windows): the Windows CI build is the first compile.
public sealed partial class MainWindow
{
    bool odBusy;

    // true = the tunnel program is there now (or was already). false = not available (the caller stops quietly; the reason is shown here).
    async Task<bool> EnsureTunnelProgramAsync()
    {
        if (QuickTunnel.Available) return true;
        if (odBusy || !OnDemandBinaries.CanDownloadCloudflared || GlobalLinkSupport.Check(out _) != GlobalLinkStatus.NotBundled) return false;
        odBusy = true;
        try
        {
            if (!await Confirm("Download the internet link program?", "\"Share globally\" needs a small helper program (about 40 MB) from Cloudflare. Move It downloads it once and only keeps it if it is exactly the version it was built for. Nothing else is downloaded.", "Download", "Not now")) return false;
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var prog = new Progress<double>(p => ShowToolStatus($"Downloading… {p:0}%", p));
            ShowToolStatus("Downloading…", 0);
            (bool ok, string why) r;
            try { r = await OnDemandBinaries.EnsureCloudflaredAsync(prog, cts.Token); } finally { HideToolStatus(); }
            if (!r.ok) { await Msg("Could not get the link program", r.why + "\n\n\"Share locally\" still works."); return false; }
            return QuickTunnel.Available;
        }
        finally { odBusy = false; }
    }
}
