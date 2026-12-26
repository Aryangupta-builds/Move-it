using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Phase 8: laptop receive with several devices at once.
// The Receiver (Transfer.cs) gives every transfer an id ("s1", "s2", ...) in RxEvent.Id and Prog.Id. This file keeps one row per id on the live receive screen:
// name, progress, speed, files, and its own Cancel button. One device cancelling, failing or finishing never touches the others.
// The old single-transfer controls (RxProgCard, the File / Format / Size grid, "Cancel transfer") are only used for the phone / browser receive (phoneMode).
// Files: with a staging folder every transfer writes into its own sub folder (stage\s1, stage\s2), and each one is moved to the save folder when ITS transfer ends.
public sealed partial class MainWindow
{
    sealed class RxSess
    {
        public string Id = "", Name = "", Type = "", Stage = "";
        public int Count; public long Total;
        public readonly RateMeter Rate = new();
        public long StartMs; public double Peak;
        public bool Receiving, Ended, Settled;   // Settled: its files were moved (or there was nothing to move)
        public RxEvent? End;
        public Prog? Last;
        public Border Row = null!; public TextBlock NameTb = null!, StateTb = null!, StatTb = null!; public ProgressBar Bar = null!; public Button CancelBtn = null!;
    }

    readonly Dictionary<string, RxSess> rxSess = new();   // UI thread only
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Prog> rxLatestById = new();   // written by receive threads, read by the UI timer
    readonly SemaphoreSlim rxSaveGate = new(1);
    StackPanel? rxRows; Grid? rxInfoGrid;
    int rxActiveN;          // number of running transfers (read from receive threads)
    bool rxFinalized;       // the final "saved to" step of this batch was done

    int RxActiveCount() => rxSess.Values.Count(x => !x.Ended);

    void RxEnsureRows()
    {
        if (rxRows != null) return;
        var panel = (StackPanel)RxBottom.Child;
        rxRows = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        panel.Children.Insert(1, rxRows);
        rxInfoGrid = panel.Children.OfType<Grid>().FirstOrDefault();   // the File / Format / Size / Files grid of the single-transfer view
    }

    void RxMultiReset()
    {
        rxSess.Clear(); rxLatestById.Clear(); rxFinalized = false; Volatile.Write(ref rxActiveN, 0);
        if (rxRows != null) { rxRows.Children.Clear(); rxRows.Visibility = Visibility.Collapsed; }
        if (rxInfoGrid != null) rxInfoGrid.Visibility = Visibility.Visible;
    }

    void RxBuildRow(RxSess ss)
    {
        var icon = new FontIcon { Glyph = "\uE7F8", FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
        ss.NameTb = new TextBlock { Text = ss.Name == "" ? "Laptop" : ss.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ss.StateTb = new TextBlock { Text = "Connected", Style = Sty("MiCaption"), VerticalAlignment = VerticalAlignment.Center };
        ss.Bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, CornerRadius = new CornerRadius(4) };
        ss.StatTb = new TextBlock { Style = Sty("MiCaption"), TextWrapping = TextWrapping.Wrap, Text = ss.Count > 0 ? $"{ss.Count:N0} file(s), {Fmt(ss.Total)}. Waiting for the first file…" : "Waiting for the files…" };
        ss.CancelBtn = new Button { Content = "Cancel", Style = Sty("MiButton"), VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(14, 5, 14, 5) };
        var one = ss;
        ss.CancelBtn.Click += async (_, _) => await RxCancelOne(one);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ss.CancelBtn, "Cancel the transfer from " + ss.NameTb.Text);

        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(icon);
        Grid.SetColumn(ss.NameTb, 1); head.Children.Add(ss.NameTb);
        Grid.SetColumn(ss.StateTb, 2); head.Children.Add(ss.StateTb);
        var left = new StackPanel { Spacing = 6 };
        left.Children.Add(head); left.Children.Add(ss.Bar); left.Children.Add(ss.StatTb);
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(left);
        Grid.SetColumn(ss.CancelBtn, 1); g.Children.Add(ss.CancelBtn);
        ss.Row = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 255, 255, 255)), Child = g };
    }

    async Task RxCancelOne(RxSess ss)
    {
        if (ss.Ended || rx == null) return;
        if (!await Confirm("Cancel the transfer from " + (ss.Name == "" ? "this device" : ss.Name) + "?", "Files that already finished are kept. The file in progress is deleted and the sender is told. Other transfers go on.", "Cancel transfer", "Keep receiving")) return;
        if (ss.Ended) return;
        ss.CancelBtn.IsEnabled = false; ss.StateTb.Text = "Cancelling…";
        rx?.CancelTransfer(ss.Id);
    }

    string RxDevicesText() { var names = rxSess.Values.Where(x => !x.Ended).Select(x => x.Name == "" ? "Laptop" : x.Name).ToList(); return names.Count == 0 ? "—" : names.Count == 1 ? names[0] + " • Laptop" : $"{names.Count} devices"; }

    void RxMultiEvent(RxEvent ev)
    {
        switch (ev.State)
        {
            case RxState.Connected: RxMultiConnected(ev); break;
            case RxState.Complete: case RxState.Cancelled: case RxState.Failed: case RxState.Disconnected: RxMultiFinish(ev); break;
            default: break;
        }
    }

    void RxMultiConnected(RxEvent ev)
    {
        RxEnsureRows();
        bool first = rxSess.Values.All(x => x.Ended);   // nothing was running: the live view starts now
        if (first) { foreach (var old in rxSess.Values.ToList()) { rxRows!.Children.Remove(old.Row); } rxSess.Clear(); rxFinalized = false; }   // a new batch: the rows of the last one go
        var ss = new RxSess { Id = ev.Id, Name = ev.Device, Type = ev.DeviceType, Count = ev.Count, Total = ev.Total, Stage = stage != "" ? Path.Combine(stage, ev.Id) : "" };
        RxBuildRow(ss);
        rxSess[ss.Id] = ss; rxRows!.Children.Add(ss.Row);
        Volatile.Write(ref rxActiveN, RxActiveCount());
        peerName = ev.Device; peerType = ev.DeviceType; rxCount = ev.Count; rxTotal = ev.Total;
        rxEnded = false; rxFinalized = false;
        RxNote.Visibility = Visibility.Collapsed; ShowRxResult(false); InstallBtn.Visibility = Visibility.Collapsed; RxOpenBtn.Visibility = Visibility.Collapsed;
        RxDevice.Text = RxDevicesText();
        rxConnected = true;
        RxProgCard.Visibility = Visibility.Collapsed; if (rxInfoGrid != null) rxInfoGrid.Visibility = Visibility.Collapsed;
        rxRows.Visibility = Visibility.Visible;
        RxCancelBtn.Content = "Cancel all transfers"; RxCancelBtn.IsEnabled = true;
        RxCancelBtn.Visibility = RxActiveCount() >= 2 ? Visibility.Visible : Visibility.Collapsed;
        if (first || RxLiveView.Visibility != Visibility.Visible) { ShowRxLive(true); Particle.Start(); Particle.SetDevice(peerType); Particle.Connect(); }
        rxPanelOk = true; ShowRxPanel(true);
        RxStatus.Text = ev.Message; SetRxState(RxActiveCount() >= 2 ? $"{RxActiveCount()} devices" : "Connected");
        CloseAllowWait();
    }

    // every ~120 ms: apply the newest report of every running transfer
    void RxMultiTick()
    {
        long now = Environment.TickCount64; long done = 0, total = 0; double speed = 0; int running = 0;
        foreach (var kv in rxLatestById.ToArray())
        {
            if (!rxSess.TryGetValue(kv.Key, out var ss) || ss.Ended) { rxLatestById.TryRemove(kv.Key, out _); continue; }
            var p = kv.Value; ss.Last = p;
            if (!ss.Receiving) { ss.Receiving = true; ss.StartMs = now; ss.Rate.Reset(); }
            double sp = ss.Rate.Update(p.Done, now); if (sp > ss.Peak) ss.Peak = sp;
            double pct = p.Total == 0 ? 100 : 100.0 * p.Done / p.Total;
            ss.Bar.Value = pct; ss.StateTb.Text = $"{pct:0}%";
            ss.StatTb.Text = (sp > 0 ? Fmt(sp) + "/s" : "—") + (p.Count > 0 ? $"  •  File {p.Index:N0} of {p.Count:N0}" : "") + $"  •  {Fmt(p.Done)} of {Fmt(p.Total)}  •  " + AppInfo.Eta(p.Total - p.Done, sp) + (string.IsNullOrEmpty(p.File) ? "" : "\n" + p.File);
            done += p.Done; total += p.Total; speed += sp; running++;
        }
        if (running == 0) return;
        if (!rxReceiving)
        {
            rxReceiving = true; rxEnded = false; HideRxPill(); Particle.BeginTransfer(); rxPanelOk = true; ShowRxPanel(true);
            rxRate.Reset(); rxStartMs = now; rxPeak = 0; CloseAllowWait();
            RxStatus.Text = RxActiveCount() >= 2 ? $"Receiving from {RxActiveCount()} devices…" : $"Receiving from {RxDevicesText().Split(' ')[0]}…"; SetRxState("Receiving");
        }
        double allPct = total == 0 ? 100 : 100.0 * done / total;
        Particle.SetProgress(allPct);
        RxStatus.Text = RxActiveCount() >= 2 ? $"Receiving from {RxActiveCount()} devices…" : RxStatus.Text;
        RxDevice.Text = RxDevicesText();
        TrayProgress("receiving", new Prog(done, total, speed));   // one tray / toast line for all of them together
    }

    void RxMultiFinish(RxEvent ev)
    {
        if (!rxSess.TryGetValue(ev.Id, out var ss) || ss.Ended) return;
        ss.Ended = true; ss.End = ev; rxLatestById.TryRemove(ev.Id, out _);
        Volatile.Write(ref rxActiveN, RxActiveCount());
        if (rxSess.Count <= 1) RxSessionFinish(ev);   // the Receive radar's record only follows a single transfer
        int gen = rxGen;
        bool was = ss.Receiving;
        ss.CancelBtn.Visibility = Visibility.Collapsed;
        var files = ev.Files ?? new List<ReceivedFile>();
        long size = ev.Total > 0 ? ev.Total : files.Sum(f => f.Size);
        string who = ss.Name == "" ? "Device" : ss.Name, hist;
        if (ev.State == RxState.Complete)
        {
            hist = ev.Problems is { Count: > 0 } ? "Partial" : "Completed";
            ss.Bar.Value = 100; ss.StateTb.Text = hist == "Partial" ? "Done with problems" : "Done";
            ss.StatTb.Text = ev.Message + (ev.Problems is { Count: > 0 } bad ? "\nNot saved:\n" + Some(bad) : "");
            HistoryStore.Add(new HistoryEntry(DateTime.Now, "Received", who, files.Count, size, hist, ss.Type));
            MarkTransferred();
        }
        else
        {
            hist = ev.State == RxState.Cancelled ? "Cancelled" : ev.State == RxState.Disconnected ? "Disconnected" : "Failed";
            ss.StateTb.Text = hist; ss.StatTb.Text = ev.Message;
            if (was || ev.State != RxState.Failed) HistoryStore.Add(new HistoryEntry(DateTime.Now, "Received", who, 0, ss.Total, hist, ss.Type));
        }
        if (was)
        {
            int ok = files.Count, nbad = ev.Problems?.Count ?? 0;
            SaveSimpleReport("Receive", who, DeviceName, DateTime.Now.AddMilliseconds(ss.StartMs - Environment.TickCount64), Math.Max(ss.Count, ok + nbad), ok, nbad, null, size > 0 ? size : ss.Total, hist, ev.Problems, null);
        }
        // its own files: Complete = ask about files that already exist, then move; otherwise the finished files are kept
        if (ev.State == RxState.Complete) _ = RxMultiSave(ss, ev, gen); else _ = RxMultiFlush(ss, gen);

        RxDevice.Text = RxDevicesText();
        RxCancelBtn.Visibility = RxActiveCount() >= 2 ? Visibility.Visible : Visibility.Collapsed;
        if (RxActiveCount() == 0) RxMultiAllEnded(ev);
        else SetRxState(RxActiveCount() >= 2 ? $"{RxActiveCount()} devices" : "Receiving");
    }

    // the last running transfer ended: one summary, the buttons, and the cancel / error look when nothing was received
    void RxMultiAllEnded(RxEvent last)
    {
        CloseAllowWait();
        var all = rxSess.Values.ToList();
        int ok = all.Count(x => x.End?.State == RxState.Complete), canc = all.Count(x => x.End?.State == RxState.Cancelled), bad = all.Count - ok - canc;
        int fileCount = all.Where(x => x.End?.State == RxState.Complete).Sum(x => x.End?.Files?.Count ?? 0);
        rxReceiving = false; rxConnected = false; rxTimer.Stop(); rxPollTimer.Stop(); terminalAt = Environment.TickCount64;
        Interlocked.Exchange(ref rxLatest, null); rxLatestById.Clear();
        RxProgCard.Visibility = Visibility.Collapsed; RxCancelBtn.Visibility = Visibility.Collapsed;
        rxFatal = false;
        string title, msg, glyph; Brush dot; string state;
        if (ok > 0)
        {
            Particle.Complete();
            ShowRxPill(all.Count == 1 && fileCount == 1 && last.Files is { Count: 1 } one ? "Received " + one[0].Name : $"Received {fileCount:N0} file(s)");
            title = all.Count == 1 ? "Transfer Complete" : "All transfers finished"; glyph = "\uE73E"; dot = Res("OkBrush"); state = "Complete";
            msg = all.Count == 1 ? last.Message : $"{ok} of {all.Count} device(s) finished, {fileCount:N0} file(s) received" + (canc + bad > 0 ? $". {canc} cancelled, {bad} failed." : ".");
        }
        else
        {
            Particle.Error();
            bool onlyCancel = canc > 0 && bad == 0;
            title = onlyCancel ? "Transfer cancelled" : "Transfer failed"; glyph = onlyCancel ? "\uE711" : "\uE7BA"; dot = Res("ErrBrush"); state = onlyCancel ? "Cancelled" : "Failed";
            msg = last.Message;
        }
        SetRxState(state); RxStatus.Text = title;
        RxResIcon.Glyph = glyph; RxResDot.Fill = dot; RxResTitle.Text = title; RxResMsg.Text = msg;
        RxResDetails.Text = ok > 0 ? "Saving the files…" : "Files that finished before the stop are kept. The file in progress was deleted.";
        RxAgainBtn.Content = ok > 0 ? "Receive more" : "Try again";
        RxOpenBtn.Visibility = Visibility.Collapsed; InstallBtn.Visibility = Visibility.Collapsed;
        ShowRxLive(true); rxPanelTimer.Stop(); rxPanelOk = true; ShowRxPanel(true);
        ShowRxResult(true);
        rxEnded = ok == 0;
        if (ok == 0 && last.State == RxState.Cancelled)   // show the reason for a moment, then Home (never back to the scan / radar page)
        {
            _ = HomeAfterCancelAsync(rxGen);
        }
        RxMultiFinalize();
    }

    async Task HomeAfterCancelAsync(int gen)
    {
        await Task.Delay(3000);   // Task.Delay cannot fail here: there is no token
        DispatcherQueue.TryEnqueue(() =>   // back on the UI thread whatever thread this resumed on
        {
            if (gen != rxGen || !rxEnded || rxReceiving || rxConnected || current != RxPage) return;
            StopAll(); RxSessionCancel(); ShowPage(HomePage);
        });
    }

    async Task RxMultiSave(RxSess ss, RxEvent ev, int gen)
    {
        var files = ev.Files ?? new List<ReceivedFile>();
        await rxSaveGate.WaitAsync();   // one transfer saves at a time, so the "files already exist" question is asked one at a time
        try
        {
            await OfferClipboardThen(files, ss.Stage, ss.Name, async () =>
            {
                string target = dest;
                try
                {
                    var (mode, note) = await ChooseConflictMode(ss.Stage, target);
                    if (ss.Stage != "") await Task.Run(() => MoveStaged(ss.Stage, target, mode));
                    savedTo = target;
                    if (gen == rxGen) ss.StatTb.Text = $"{files.Count:N0} file(s) saved to {target}" + note.Replace("\n", " ");
                }
                catch (Exception ex)
                {
                    if (gen == rxGen) ss.StatTb.Text = "Could not save the files: " + Plain.Why(ex) + (ss.Stage != "" ? ". They are still in: " + ss.Stage : "");
                }
            });
        }
        finally { rxSaveGate.Release(); }
        ss.Settled = true;
        if (gen == rxGen) RxMultiFinalize();
    }

    async Task RxMultiFlush(RxSess ss, int gen)
    {
        int n = 0;
        if (ss.Stage != "")
        {
            await rxSaveGate.WaitAsync();
            try { n = await Task.Run(() => MoveStaged(ss.Stage, dest)); } catch { } finally { rxSaveGate.Release(); }
        }
        if (n > 0) { savedTo = dest; if (gen == rxGen) ss.StatTb.Text += $"\n{n:N0} finished file(s) saved to {dest}"; }
        ss.Settled = true;
        if (gen == rxGen) RxMultiFinalize();
    }

    // when every transfer of the batch ended AND its files were moved: show where they are, offer the next steps once
    void RxMultiFinalize()
    {
        if (rxFinalized || rxSess.Count == 0 || rxSess.Values.Any(x => !x.Ended || !x.Settled)) return;
        rxFinalized = true;
        bool anyOk = rxSess.Values.Any(x => x.End?.State == RxState.Complete);
        bool clean = rxSess.Values.All(x => x.End?.State == RxState.Complete && x.End.Problems is not { Count: > 0 });
        int files = rxSess.Values.Sum(x => x.End?.State == RxState.Complete ? x.End.Files?.Count ?? 0 : 0);
        if (savedTo != "") { RxOpenBtn.Visibility = Visibility.Visible; RxResDetails.Text = (anyOk ? "Saved to: " : "Finished files saved to: ") + savedTo; }
        else if (anyOk) RxResDetails.Text = "";
        if (!anyOk) return;
        InstallBtn.Visibility = File.Exists(Path.Combine(dest, "AppList", "apps.json")) ? Visibility.Visible : Visibility.Collapsed;
        if (cfg.OpenWhenDone) OpenDest();
        if (DesktopLook.FindManifest(dest) != null || BluetoothMigration.FindManifest(dest) != null) _ = OfferAfterReceive(dest);   // the old laptop sent its desktop shortcuts, wallpaper or Bluetooth list
        else if (clean && InstallBtn.Visibility != Visibility.Visible) ShowTransferDone($"{files:N0} file{(files == 1 ? "" : "s")} saved to {dest}");
    }
}
