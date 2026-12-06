using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace MoveIt;

// "Not working? Check why": plain words about the usual reasons a phone cannot open the QR code / link of this laptop.
// Written, NOT compiled, NOT tested.
public static class NetDiag
{
    public static async Task<string> RunAsync(int port, bool anywhere, string worker)
    {
        var sb = new StringBuilder();
        string ip = Net.LocalIp();
        bool badIp = ip == "127.0.0.1" || ip.StartsWith("169.254.");
        sb.AppendLine("1. Address in the QR code: " + ip);
        if (badIp) sb.AppendLine("   PROBLEM: a phone cannot reach this address. Join the same Wi-Fi as the phone, or turn on the phone's hotspot and join it.");
        sb.AppendLine();

        sb.AppendLine("2. Network adapters that are up:");
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var v4 = ni.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork).Select(u => u.Address.ToString()).ToList();
                if (v4.Count > 0) sb.AppendLine("   - " + ni.Name + ": " + string.Join(", ", v4));
            }
        }
        catch { sb.AppendLine("   (could not read the adapters)"); }
        sb.AppendLine("   If a VPN or a virtual machine is listed first, the QR code may carry its address. Turn it off and try again.");
        sb.AppendLine();

        bool local = await CanConnect("127.0.0.1", port);
        bool lan = !badIp && await CanConnect(ip, port);
        sb.AppendLine("3. Move It is listening on port " + port + ": " + (local ? "yes" : "NO"));
        if (!local) sb.AppendLine("   Another program or another Move It window may already use this port. Close it, close this page and open it again.");
        else if (!lan && !badIp) sb.AppendLine("   Reachable from this laptop but not on " + ip + ". Security software or the firewall may block it.");
        sb.AppendLine();

        sb.AppendLine("4. Windows Firewall: " + Firewall());
        sb.AppendLine("   If the network is set to Public, Windows blocks other devices. Set it to Private (Settings > Network & internet > Wi-Fi > your network > Private).");

        if (anywhere)
        {
            sb.AppendLine();
            sb.AppendLine("5. From anywhere (internet link):");
            sb.AppendLine("   Tunnel program inside Move It: " + (QuickTunnel.Available ? "yes" : "NO (this copy of Move It has no cloudflared.exe)"));
            if (worker != "")
            {
                try
                {
                    using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
                    using var r = await h.GetAsync(worker + "/");
                    sb.AppendLine("   Short link service (" + worker + "): answers (" + (int)r.StatusCode + ")");
                }
                catch { sb.AppendLine("   Short link service (" + worker + "): does NOT answer. Check the internet connection and the Worker address in Settings."); }
            }
        }
        return sb.ToString().TrimEnd();
    }

    static async Task<bool> CanConnect(string host, int port)
    {
        try { using var c = new TcpClient(); using var cts = new CancellationTokenSource(2500); await c.ConnectAsync(host, port, cts.Token); return true; }
        catch { return false; }
    }

    static string Firewall()
    {
        try
        {
            var psi = new ProcessStartInfo("netsh", "advfirewall firewall show rule name=MoveIt") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(4000);
            return p.ExitCode == 0 && o.Contains("MoveIt", StringComparison.OrdinalIgnoreCase)
                ? "a Move It rule exists."
                : "no Move It rule found. Windows asks \"Allow\" the first time; if you pressed Cancel, the phone is blocked. Run the first-time setup firewall step again, or allow Move It in Windows Security > Firewall.";
        }
        catch { return "could not check."; }
    }
}
