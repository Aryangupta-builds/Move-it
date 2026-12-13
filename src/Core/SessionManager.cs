namespace MoveIt;

// One place for the Explorer, Send and Receive screens: the device list and the transfer sessions.
public sealed class SessionManager
{
    public static SessionManager Shared { get; } = new();
    const int KeepFinished = 20;

    readonly object gate = new();
    readonly List<TransferSession> sessions = new();
    public DeviceRegistry Devices { get; } = new();
    public event Action<TransferSession>? SessionChanged;   // may be raised on a worker thread

    public IReadOnlyList<TransferSession> Sessions { get { lock (gate) return sessions.ToList(); } }

    // a device has at most one unfinished session: asking again gives the same one back
    public TransferSession Open(DiscoveredDevice device, bool incoming = false)
    {
        TransferSession s;
        lock (gate)
        {
            var running = sessions.FirstOrDefault(x => !x.Now.Finished && x.Incoming == incoming && x.Device.Channel == device.Channel && x.Device.Address == device.Address);
            if (running != null) return running;
            foreach (var old in sessions.Where(x => x.Now.Finished).SkipLast(KeepFinished - 1).ToList()) sessions.Remove(old);
            s = new TransferSession(device, incoming);
            s.Changed += x => SessionChanged?.Invoke(x);
            sessions.Add(s);
        }
        try { SessionChanged?.Invoke(s); } catch { }
        return s;
    }

    public void CancelAll() { foreach (var s in Sessions) s.Cancel(); }
}
