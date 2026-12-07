namespace MoveIt;

// Spec 11/12 + Task 6: after a send failed because the connection dropped (Wi-Fi or wired), watch for the other laptop to answer again for up to 3 minutes: first on the same route, then on every other route
// that reached it before the send (found by NetRoutePick). A route counts only when the pairing code is accepted AND the same Move It answers (random instance id, or the name for an older version).
// Default (Settings > "Reconnect and resume automatically" on): once the other laptop answers again, the transfer is resumed by itself (AutoResume in Pending.cs, at most 5 times until a transfer finishes).
// Off: it only DETECTS and tells the user, who presses "Resume interrupted transfer". When another route answers, the address and adapter for the next send are switched to it (not while a send is running).
// Resume itself: verified files are not sent again, and a big file continues from its saved chunks (the partial files are kept per laptop name, not per address, so a new route finds them).
// The other laptop sees a new sender address and may ask for permission again: that is intended.
public sealed partial class MainWindow
{
    CancellationTokenSource? reconCts;

    void StartReconnectWatch()
    {
        if (PendingStore.Load() == null || targetIp == "") return;
        reconCts?.Cancel(); reconCts = new(); var tok = reconCts.Token;
        string ip = targetIp, code = targetCode, name = targetName; string? bind0 = Net.BindIp, inst0 = netPeerInst;
        var routes = new List<(string Peer, string? Bind)> { (ip, bind0) };
        foreach (var r in netRoutes) if (r.PeerIp != ip) routes.Add((r.PeerIp, r.BindIp));
        _ = Task.Run(async () =>
        {
            var end = DateTime.UtcNow.AddMinutes(3);
            while (DateTime.UtcNow < end && !tok.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(6000, tok);
                    foreach (var (peer, bind) in routes)
                    {
                        try
                        {
                            using var to = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            using var linked = CancellationTokenSource.CreateLinkedTokenSource(to.Token, tok);
                            var info = await Sender.Probe(peer, code, linked.Token, bind);
                            bool same = inst0 != null && info.Inst != null ? inst0 == info.Inst : string.Equals(info.Name, name, StringComparison.OrdinalIgnoreCase);
                            if (!same) continue;
                            DispatcherQueue.TryEnqueue(() =>
                            {
                                if (Sending) return;
                                bool other = peer != ip;
                                if (other) { targetIp = peer; Net.BindIp = bind; }
                                bool auto = cfg.AutoResume && autoTries < 5;
                                TxResDetails.Text += $"\n\nThe connection to {name} is back ({ActiveLink(peer)})." + (other ? $" It answers on another route than before ({peer}), which is used from now on." : "")
                                    + (auto ? " Resuming automatically: files that were already verified are not sent again." : " Go to the Send page and press \"Resume interrupted transfer\". Files that were already verified are not sent again.");
                                if (auto) { autoTries++; _ = AutoResume(); }
                            });
                            return;
                        }
                        catch (OperationCanceledException) when (tok.IsCancellationRequested) { return; }
                        catch { }
                    }
                }
                catch (OperationCanceledException) when (tok.IsCancellationRequested) { return; }
                catch { }
            }
        });
    }
}
