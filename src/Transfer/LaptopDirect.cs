using System.Net.NetworkInformation;
using Windows.Devices.WiFiDirect;
using Windows.Security.Credentials;

namespace MoveIt;

// Wi-Fi Direct on the laptop (Phone to PC without a router or shared Wi-Fi).
// The laptop starts a Wi-Fi Direct group in "legacy mode" (it looks like a normal Wi-Fi network with a name and a password), so the phone joins it
// with the same WifiNetworkSpecifier code that Phone to Phone already uses. The QR code carries ssid + pass next to the usual address and pairing code.
// Needs a Wi-Fi card with Wi-Fi Direct support (most laptops from the last years). If the card cannot do it, Start returns the reason and the normal Wi-Fi way stays.
// NOT TESTED on real hardware yet.
static class LaptopDirect
{
    static WiFiDirectAdvertisementPublisher? pub;
    static string? prevShareIp; static bool ipSet;
    public static bool On => pub != null;

    public record Result(bool Ok, string Ssid, string Pass, string Ip, string Error);

    public static async Task<Result> StartAsync()
    {
        Stop();
        try
        {
            string ssid = "DIRECT-MI-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(2));
            string pass = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant() + "mi";   // 14 characters, within 8 to 63
            var p = new WiFiDirectAdvertisementPublisher();
            p.Advertisement.IsAutonomousGroupOwnerEnabled = true;
            p.Advertisement.LegacySettings.IsEnabled = true;
            p.Advertisement.LegacySettings.Ssid = ssid;
            p.Advertisement.LegacySettings.Passphrase = new PasswordCredential { Password = pass };
            var started = new TaskCompletionSource<string>();
            p.StatusChanged += (s, a) =>
            {
                if (a.Status == WiFiDirectAdvertisementPublisherStatus.Started) started.TrySetResult("");
                else if (a.Status == WiFiDirectAdvertisementPublisherStatus.Aborted) started.TrySetResult("Windows stopped Wi-Fi Direct (" + a.Error + ").");
            };
            p.Start();
            var first = await Task.WhenAny(started.Task, Task.Delay(8000));
            if (first != started.Task) { try { p.Stop(); } catch { } return new(false, "", "", "", "Wi-Fi Direct did not start in time. Turn Wi-Fi on and try again."); }
            string err = await started.Task;
            if (err != "") { try { p.Stop(); } catch { } return new(false, "", "", "", err); }
            pub = p;
            // the group's own address (Windows gives 192.168.137.1): wait a little until the network card has it
            string ip = "";
            for (int i = 0; i < 20 && ip == ""; i++) { ip = FindIp(); if (ip == "") await Task.Delay(500); }
            if (ip == "") { Stop(); return new(false, "", "", "", "Wi-Fi Direct started, but this laptop did not get an address for it. Use the normal Wi-Fi way."); }
            prevShareIp = Net.ShareIp; Net.ShareIp = ip; ipSet = true;
            return new(true, ssid, pass, ip, "");
        }
        catch (Exception ex) { Stop(); return new(false, "", "", "", "This laptop cannot start Wi-Fi Direct: " + ex.Message); }
    }

    static string FindIp()
    {
        try
        {
            string any = "";
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var u in n.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    string a = u.Address.ToString();
                    if (a.StartsWith("192.168.137.")) return a;
                    if (n.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase)) any = a;
                }
            }
            return any;
        }
        catch { return ""; }
    }

    public static void Stop()
    {
        try { pub?.Stop(); } catch { }
        pub = null;
        if (ipSet) { Net.ShareIp = prevShareIp; ipSet = false; }
    }
}
