namespace MoveIt;

// The devices seen by the running scans, one entry per discovery channel and address.
// Being listed here gives a device no access to anything. Changed may be raised on a worker thread.
public sealed class DeviceRegistry
{
    readonly object gate = new();
    readonly Dictionary<(DiscoveryChannel, string), (DiscoveredDevice Device, long Seen)> map = new();
    public event Action? Changed;

    // an open phone app is asked every 1.5 s (same 8 s as PhoneFindUi.cs); a laptop sender announces itself every 2 s; the other two scans run in rounds of up to 6 s
    static long ExpiryMs(DiscoveryChannel c) => c is DiscoveryChannel.PhoneApp or DiscoveryChannel.LaptopSender ? 8000 : 15000;

    public IReadOnlyList<DiscoveredDevice> Devices
    {
        get { lock (gate) return map.Values.Select(v => v.Device).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Address).ToList(); }
    }

    public void Report(DiscoveredDevice device)
    {
        bool changed;
        lock (gate)
        {
            var key = (device.Channel, device.Address);
            changed = !map.TryGetValue(key, out var old) || old.Device != device;
            map[key] = (device, Environment.TickCount64);
        }
        if (changed) Raise();
    }

    public void Prune()
    {
        bool removed = false;
        lock (gate)
        {
            long now = Environment.TickCount64;
            foreach (var key in map.Where(p => now - p.Value.Seen > ExpiryMs(p.Key.Item1)).Select(p => p.Key).ToList()) removed |= map.Remove(key);
        }
        if (removed) Raise();
    }

    public void Clear()
    {
        bool had;
        lock (gate) { had = map.Count > 0; map.Clear(); }
        if (had) Raise();
    }

    // Repeats every source until "stop" is cancelled. A source that fails is reported and tried again; the others keep running.
    public Task ScanAsync(IReadOnlyList<IDiscoverySource> sources, CancellationToken stop, Action<DiscoveryChannel, Exception>? failed = null)
    {
        var runs = sources.Select(source => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                int pause = 500;
                try { await source.ScanAsync(d => { if (!stop.IsCancellationRequested) Report(d); }, stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                catch (Exception ex) { pause = 2000; try { failed?.Invoke(source.Channel, ex); } catch { } }
                try { await Task.Delay(pause, stop); } catch (OperationCanceledException) { break; }
            }
        })).ToList();
        runs.Add(Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { break; }
                Prune();
            }
        }));
        return Task.WhenAll(runs);
    }

    void Raise() { try { Changed?.Invoke(); } catch { } }   // a page that fails to redraw must not end the scan
}
