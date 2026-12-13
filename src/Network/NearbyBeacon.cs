using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// NEARBY: while MOVE IT is open on this laptop, phones (and later other laptops) on the same network can find it.
// A phone broadcasts "MOVEIT-NEARBY?" to UDP port 50509; this answers with the laptop name, the receive port and whether
// the laptop is ready to receive right now (the Receive page is open = a WebShare is running). No file or pairing code is ever sent here.
public static class Nearby
{
    public const int BeaconPort = 50509;
    static volatile string? shareCode;   // pairing code of the running Receive page
    static HashSet<string> wrongCodes = new();
    public static void SetCode(string? code) { shareCode = code; wrongCodes = new(); }
    static readonly object gate = new();
    static CancellationTokenSource? cts;
    public static Action<string>? Wake;   // set by the main window: "files" = open the phone file receive page, "all" = open the Android migration page
    static int receivers;   // how many receive sessions are open right now

    public static void ReceiverOn() => Interlocked.Increment(ref receivers);
    public static void ReceiverOff() { if (Interlocked.Decrement(ref receivers) < 0) Interlocked.Exchange(ref receivers, 0); }

    public static void Start(Func<string> deviceName)
    {
        lock (gate) { if (cts != null) return; cts = new CancellationTokenSource(); }
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                using var u = new UdpClient(AddressFamily.InterNetwork);
                u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                u.Client.Bind(new IPEndPoint(IPAddress.Any, BeaconPort));
                while (!token.IsCancellationRequested)
                {
                    var r = await u.ReceiveAsync(token);
                    var msg = Encoding.ASCII.GetString(r.Buffer);
                    if (msg.StartsWith("MOVEIT-WAKE:")) { try { Wake?.Invoke(msg.Substring(12)); } catch { } continue; }   // a phone tapped this laptop while it was not on the Receive page
                    if (msg.StartsWith("MOVEIT-CODE:"))
                    {
                        var want = shareCode;
                        if (want == null || wrongCodes.Count >= 10) continue;
                        if (msg.Substring(12) != want) { wrongCodes.Add(msg.Substring(12)); continue; }
                        var found = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { app = "moveit-code", port = WebShare.Port }));
                        await u.SendAsync(found, found.Length, r.RemoteEndPoint);
                        continue;
                    }
                    if (msg != "MOVEIT-NEARBY?") continue;
                    string name; try { name = deviceName(); } catch { name = Environment.MachineName; }
                    var json = JsonSerializer.Serialize(new { app = "moveit", name, port = WebShare.Port, ready = Volatile.Read(ref receivers) > 0 });
                    var b = Encoding.UTF8.GetBytes(json);
                    await u.SendAsync(b, b.Length, r.RemoteEndPoint);
                }
            }
            catch { }
        });
    }

    public static void Stop() { lock (gate) { try { cts?.Cancel(); } catch { } cts = null; } }
}
