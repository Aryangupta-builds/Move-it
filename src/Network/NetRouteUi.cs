namespace MoveIt;

// Task 6: automatic route choice before a send. Only when this laptop and the other one can reach each other over MORE than one network (for example Wi-Fi and a cable).
// With one route nothing is measured. A manual choice (Settings > connection for sending) is never changed; in Cable mode only cable adapters are used, in Wireless mode only Wi-Fi adapters.
public sealed partial class MainWindow
{
    List<(string PeerIp, string BindIp)> netRoutes = new();   // every route that reached the laptop we send to (used by the reconnect watch)
    string? netPeerInst;                                      // random id of the other laptop's running Move It (null = older version)
    string? netAutoBindIp;                                    // the adapter address this code chose itself (so it can tell it from a manual choice)

    List<NetPath> NetAllowed()
    {
        var all = NetPaths.Discover();
        if (!linkActive) return all;
        return useCable ? all.Where(x => x.Wired).ToList() : all.Where(x => x.Kind == "Wi-Fi").ToList();
    }

    /// <summary>Returns the explanation to show (empty when nothing was chosen). Sets targetIp / Net.BindIp only to a route that passed the pairing code and the same-laptop check.</summary>
    async Task<string> NetRoutePick(CancellationToken tok)
    {
        netRoutes = new();
        if (netAutoBindIp != null && Net.BindIp == netAutoBindIp) Net.BindIp = null;   // undo our own earlier choice; a different value is the person's choice and stays
        netAutoBindIp = null;
        if (!linkActive && Net.BindIp != null) return "";
        string name = targetName;
        var allowed = await Task.Run(NetAllowed, tok);
        if (allowed.Count < 2) return "";
        var found = await Sender.Scan(allowed.Select(a => a.Local.ToString()).ToList());
        tok.ThrowIfCancellationRequested();
        var peerIps = found.Where(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)).Select(x => x.Ip).Append(targetIp).Distinct().ToList();
        var pairs = await Task.Run(() => NetRoutes.Pairs(allowed, peerIps), tok);
        foreach (var pr in pairs) netRoutes.Add((pr.PeerIp, pr.Path.Local.ToString()));
        if (pairs.Count < 2) return "";
        using var to = CancellationTokenSource.CreateLinkedTokenSource(tok); to.CancelAfter(TimeSpan.FromSeconds(45));
        var choice = await NetRoutes.ChooseAsync(pairs, targetCode, netPeerInst, name, to.Token);
        if (choice == null) return "";
        string local = choice.Best.Path.Local.ToString();
        if (choice.Best.PeerIp != targetIp || Net.BindIp != local)
        {
            targetIp = choice.Best.PeerIp; Net.BindIp = local; netAutoBindIp = local; SetWiredWatch(targetIp);
        }
        return choice.Explanation;
    }
}
