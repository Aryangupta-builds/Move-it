namespace MoveIt;

// "Update available" question. When an app (or a maker app such as G HUB or Intel DSA) has a new version, a Windows notification asks:
//   Update         -> the update runs now in the background, with the progress notification (same engine as "Keep updating in the background")
//   Skip           -> this version is not asked about again (a newer version is)
//   Always update  -> turns on "Update my apps" (AutoAppsOn): from then on updates are installed without asking
// The list comes from "winget upgrade" (official source). An app that is not in winget (the NVIDIA App is not) cannot be found here: it updates itself or from NVIDIA's page.
// It never asks during a transfer. The notification is checked by the same timer as the other automatic work (AutoUpdates.cs), at most once a day.
public sealed partial class MainWindow
{
    static List<AppUpd> askPending = new();
    bool askHooked;

    bool AskActive => cfg.AskUpdatesOn && !cfg.AutoAppsOn;

    static string SkipKey(AppUpd a) => a.Id + "|" + a.Available;

    void HookAskUpdates()
    {
        if (askHooked) return; askHooked = true;
        Toasts.Answered += act => { DispatcherQueue.TryEnqueue(async () => { try { await AskAnswer(act); } catch { } }); };
    }

    async Task AskAboutUpdates(CancellationToken ct)
    {
        if (rxReceiving || Sending) return;
        var list = ParseWinget(await RunWinget(ct, "upgrade", "--source", "winget", "--accept-source-agreements", "--disable-interactivity")).Where(a => a.Id.Length > 0 && !cfg.SkippedUpdates.Contains(SkipKey(a))).ToList();
        cfg.AskLast = DateTime.Now;
        if (list.Count == 0) return;
        askPending = list;
        string names = string.Join(", ", list.Take(3).Select(a => a.Name)) + (list.Count > 3 ? $" and {list.Count - 3} more" : "");
        if (cfg.AutoNotify) Toasts.Ask(list.Count == 1 ? "Update available" : $"{list.Count} updates available", names + ". Update now?");
    }

    async Task AskAnswer(string act)
    {
        var list = askPending.ToList();
        if (act == "skip")
        {
            foreach (var a in list) if (!cfg.SkippedUpdates.Contains(SkipKey(a))) cfg.SkippedUpdates.Add(SkipKey(a));
            if (cfg.SkippedUpdates.Count > 200) cfg.SkippedUpdates.RemoveRange(0, cfg.SkippedUpdates.Count - 200);
            askPending = new(); SaveSettings();
            return;
        }
        if (act == "always") { cfg.AutoAppsOn = true; SaveSettings(); try { RefreshAutoSummary(); } catch { } }
        // the app was closed and started again by the button: the list is gone, so look again
        if (list.Count == 0)
        {
            try { list = ParseWinget(await RunWinget(CancellationToken.None, "upgrade", "--source", "winget", "--accept-source-agreements", "--disable-interactivity")).Where(a => a.Id.Length > 0 && !cfg.SkippedUpdates.Contains(SkipKey(a))).ToList(); }
            catch { }
        }
        if (list.Count == 0) return;
        if (rxReceiving || Sending) { Toasts.Notify("Move It", "A transfer is running. Updates wait until it is finished."); return; }
        askPending = new();
        await RunBackground("Updating", list.Select(a => new BgJob(a.Name, a.Id, false)).ToList());
    }
}
