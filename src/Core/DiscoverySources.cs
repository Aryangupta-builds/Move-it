using System.Net;
using System.Net.Sockets;

namespace MoveIt;

// The three existing scans behind IDiscoverySource. Messages, ports and answers are those of the existing code.

// "locals" = adapter addresses to search on, as for Sender.Scan (null = Windows chooses)
public sealed class LaptopReceiverSource(Func<IReadOnlyList<string>?>? locals = null) : IDiscoverySource
{
    public DiscoveryChannel Channel => DiscoveryChannel.LaptopReceiver;
    public async Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var list = await Sender.Scan(locals?.Invoke());   // takes about 2 s and cannot be interrupted
        if (stop.IsCancellationRequested) return;
        foreach (var (ip, name) in list) found(new DiscoveredDevice(Channel, ip, name, Net.Port));
    }
}

public sealed class PhoneReceiverSource : IDiscoverySource
{
    public DiscoveryChannel Channel => DiscoveryChannel.PhoneReceiver;
    public Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken stop) =>
        PhoneSender.FindAsync(p => found(new DiscoveredDevice(Channel, p.Ip, p.Name, p.Port)), stop);
}

public sealed class PhoneAppSource : IDiscoverySource
{
    public DiscoveryChannel Channel => DiscoveryChannel.PhoneApp;
    public async Task ScanAsync(Action<DiscoveredDevice> found, CancellationToken stop)
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var asking = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    foreach (var b in PhoneSender.Broadcasts()) { try { await udp.SendAsync(PhoneAppProtocol.Query, PhoneAppProtocol.Query.Length, new IPEndPoint(b, PhoneAppProtocol.Port)); } catch (SocketException) { } }
                    await Task.Delay(1500, cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        });
        try
        {
            while (true)
            {
                try
                {
                    var r = await udp.ReceiveAsync(cts.Token);
                    if (PhoneAppProtocol.TryReadReply(r.Buffer, out var name)) found(new DiscoveredDevice(Channel, r.RemoteEndPoint.Address.ToString(), name, 0));
                }
                catch (SocketException) { await Task.Delay(100, cts.Token); }
            }
        }
        finally { cts.Cancel(); await asking; }
    }
}
