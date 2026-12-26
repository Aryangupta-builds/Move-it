using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// The screens of one-click bulk install: check, one consent, one progress window, one summary. The work is in BulkInstall.cs.
public sealed partial class MainWindow
{
    bool bulkBusy;

    /// false = the person did not start the install (said no, or winget is not ready). Each job's State and Note hold the result.
    async Task<bool> BulkInstallFlow(List<BulkJob> jobs)
    {
        if (bulkBusy || jobs.Count == 0) return false;
        BulkPlan.RemoveDuplicates(jobs);   // one package is installed once, whichever list it came from
        if (jobs.Count == 0) return false;
        if (!StoreEdition.Allows(StoreFeature.WingetInstall)) { await Msg("Not in the Store edition", StoreEdition.Explain(StoreFeature.WingetInstall)); return false; }
        if (!await WingetConsent()) return false;
        bulkBusy = true;
        var log = new StringBuilder();
        void Log(string s) { lock (log) log.AppendLine($"{DateTime.Now:HH:mm:ss}  {s}"); }
        try
        {
            // 1. check: is winget ready, what is already here, what cannot be installed, where are the terms
            var links = new Dictionary<BulkJob, Uri>();
            try
            {
                ShowToolStatus("Checking Windows Package Manager…");
                var problem = await BulkEngine.WingetProblem(CancellationToken.None);
                if (problem != null) { await Msg("Cannot install yet", problem); return false; }
                int n = 0;
                foreach (var j in jobs)
                {
                    ShowToolStatus($"Checking {++n} of {jobs.Count}: {j.Name}", (n - 1) * 100.0 / jobs.Count);
                    j.State = BulkState.Waiting; j.Note = "";
                    if (j.Source == "winget")
                    {
                        var st = await Winget.CheckAsync(j.Id, CancellationToken.None);
                        if (st == WgState.Installed) { j.State = BulkState.Already; continue; }
                        if (st is WgState.NoInstaller or WgState.NotFound) { j.State = BulkState.NeedsManual; j.Note = Winget.Label(st); continue; }
                    }
                    links[j] = await BulkEngine.TermsLink(j, CancellationToken.None);
                }
            }
            finally { HideToolStatus(); }
            foreach (var j in jobs.Where(x => x.State != BulkState.Waiting)) Log($"{j.State}  {j.Id}  {j.Note}");

            // 2. one consent for the whole list, then 3. install, 4. summary (Retry runs only the ones that did not work)
            var todo = jobs.Where(j => j.State == BulkState.Waiting).ToList();
            var mode = BulkMode.Silent;
            bool oneElevation = false;
            if (todo.Count > 0)
            {
                var answer = await BulkConsent(todo, jobs, links);
                if (answer == null) return false;
                oneElevation = answer.Value;
            }
            while (true)
            {
                if (todo.Count > 0) await BulkProgress(todo, mode, oneElevation, Log);
                if (!await BulkSummary(jobs, log, mode)) break;
                // Retry first asks winget again: an app that is listed now is not installed a second time
                var retry = jobs.Where(j => j.CanRetry).ToList();
                try { ShowToolStatus("Checking the apps again…"); todo = await BulkEngine.Reverify(retry, _ => { }, Log); }
                finally { HideToolStatus(); }
                mode = BulkMode.Progress;   // second try: the installer shows its progress and may ask Windows for permission
            }
            return true;
        }
        catch (Exception ex) { await Msg("Could not finish", Plain.Why(ex)); return true; }
        finally
        {
            bulkBusy = false;
            SaveBulkLog(log);
        }
    }

    // null = cancelled; true = run the list in one elevated batch
    async Task<bool?> BulkConsent(List<BulkJob> todo, List<BulkJob> all, Dictionary<BulkJob, Uri> links)
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var j in todo)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = j.Name == j.Id ? j.Id : $"{j.Name}  ({j.Id})", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var terms = new HyperlinkButton { Content = "Terms", NavigateUri = links[j], Padding = new Thickness(0) };
            Grid.SetColumn(terms, 1); row.Children.Add(terms); list.Children.Add(row);
        }
        int already = all.Count(j => j.State == BulkState.Already), manual = all.Count(j => j.State == BulkState.NeedsManual);
        bool admin = CleanAdmin.IsElevated;
        bool canBatch = !admin && StoreEdition.Allows(StoreFeature.BulkElevation) && todo.Any(BulkPlan.CanElevate) && BulkEngine.AccountCanElevate();
        var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = $"{todo.Count} app(s) will be downloaded and installed one after the other with winget, Microsoft's package manager, without setup windows where the installer supports that." +
            (already > 0 ? $"\n{already} already installed: left as they are." : "") + (manual > 0 ? $"\n{manual} cannot be installed this way: they are listed at the end." : "") });
        panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 200, Content = list });
        var one = new CheckBox { Content = "Ask Windows for administrator permission once, for the whole list", IsChecked = canBatch, Visibility = canBatch ? Visibility.Visible : Visibility.Collapsed };
        panel.Children.Add(one);
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75, Text =
            (admin ? "Move It already runs as administrator, so most installers will not ask again. " :
             canBatch ? "With the box ticked every installer in this list runs with administrator rights after one Windows prompt. Apps that refuse that are installed afterwards without it. Unticked, each installer asks by itself. " :
             "Windows may still ask for permission for single apps. To avoid that, close Move It, run it as administrator and start again. ") +
            "A few installers ignore silent mode and show their own window." });
        var agree = new CheckBox { Content = "I accept the licence terms of these apps and of the package source, and Move It may accept them for me for this list" };
        panel.Children.Add(agree);
        var dlg = ArDialog($"Install {todo.Count} app(s)?", panel);
        dlg.PrimaryButtonText = "Install"; dlg.CloseButtonText = "Cancel"; dlg.DefaultButton = ContentDialogButton.Close; dlg.IsPrimaryButtonEnabled = false;
        agree.Checked += (_, _) => dlg.IsPrimaryButtonEnabled = true; agree.Unchecked += (_, _) => dlg.IsPrimaryButtonEnabled = false;
        if (await dlg.ShowAsync() != ContentDialogResult.Primary || agree.IsChecked != true) return null;
        return canBatch && one.IsChecked == true;
    }

    static string BulkText(BulkState s) => BulkPlan.Label(s);

    // one window for the whole list
    async Task BulkProgress(List<BulkJob> todo, BulkMode mode, bool oneElevation, Action<string> log)
    {
        var head = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Starting…" };
        var counts = new TextBlock { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
        var bar = new ProgressBar { Minimum = 0, Maximum = todo.Count, Value = 0 };
        var busy = new ProgressBar { IsIndeterminate = true };
        var rows = new StackPanel { Spacing = 2 };
        var lines = todo.ToDictionary(j => j, j => new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Text = $"{j.Name}  •  {BulkPlan.Label(j.State, j.RetryPending)}" });
        foreach (var t in lines.Values) rows.Children.Add(t);
        var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
        foreach (var c in new UIElement[] { head, bar, busy, counts, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 240, Content = rows } }) panel.Children.Add(c);
        var dlg = ArDialog("Installing apps", panel); dlg.CloseButtonText = "Stop after this app";
        using var stop = new CancellationTokenSource();
        bool finished = false;
        // the window stays until the list is done; the button (and Esc) only asks to stop after the running installer
        dlg.Closing += (_, a) =>
        {
            if (finished) return;
            a.Cancel = true; stop.Cancel(); dlg.CloseButtonText = ""; head.Text = "Stopping after the app that is running…";
        };
        void Changed(BulkJob j)
        {
            lines[j].Text = $"{j.Name}  •  {BulkPlan.Label(j.State, j.RetryPending)}" + (j.Note == "" ? "" : $"  ({j.Note})");
            var c = BulkPlan.Counts(todo); int done = todo.Count - c.Remaining;
            bar.Value = done;
            counts.Text = $"{c.Installed} installed  •  {c.NotConfirmed} not confirmed  •  {c.NotInstalled} not installed  •  {c.Remaining} remaining";
            if (j.State == BulkState.Running && !stop.IsCancellationRequested) head.Text = $"Installing {j.Name}  ({done + 1} of {todo.Count})";
        }
        var opened = new TaskCompletionSource();
        dlg.Opened += (_, _) => opened.TrySetResult();
        var shown = dlg.ShowAsync();
        await opened.Task;
        Turbo.On();   // the laptop does not go to sleep in the middle of the list
        try
        {
            if (oneElevation) head.Text = "Choose Yes in the Windows permission window…";
            await BulkEngine.Run(todo, mode, oneElevation, stop.Token, Changed, log);
        }
        finally
        {
            Turbo.Off();
            finished = true; dlg.Hide();
        }
        await shown;
    }

    // true = run the unfinished ones again
    async Task<bool> BulkSummary(List<BulkJob> jobs, StringBuilder log, BulkMode mode)
    {
        var sb = new StringBuilder();
        void Group(string title, Func<BulkJob, bool> pick)
        {
            var l = jobs.Where(pick).ToList(); if (l.Count == 0) return;
            sb.Append(sb.Length > 0 ? "\n\n" : "").Append($"{title} ({l.Count})");
            foreach (var j in l) sb.Append($"\n• {j.Name}" + (j.Note == "" ? "" : $": {j.Note}"));
        }
        Group("Installed", j => j.State is BulkState.Installed or BulkState.Restart);
        foreach (var j in jobs)   // the Migration Report (MigrationReport.cs)
        {
            if (j.State is BulkState.Installed or BulkState.Restart) MigrationReport.Record(ReportGroup.Installed, j.Name + (j.State == BulkState.Restart ? " (restart needed)" : ""));
            else if (j.State is BulkState.Failed or BulkState.NeedsManual or BulkState.NeedsAdmin or BulkState.Unverified) MigrationReport.Record(ReportGroup.NeedsManualStep, j.Name + ": " + (j.State == BulkState.NeedsAdmin ? "needs administrator permission" : j.State == BulkState.NeedsManual ? "install from the maker or the Microsoft Store" : j.State == BulkState.Unverified ? "installer finished, please check it is installed" : "install failed, try again"));
        }
        Group("Already installed", j => j.State == BulkState.Already);
        Group("Failed", j => j.State == BulkState.Failed);
        Group("Installer finished, but Move It could not confirm it (not counted as installed)", j => j.State == BulkState.Unverified);
        Group("Need you (get these from the maker or the Microsoft Store)", j => j.State is BulkState.NeedsManual);
        Group("Need administrator permission", j => j.State == BulkState.NeedsAdmin);
        Group("Cancelled or not started", j => j.State is BulkState.Cancelled or BulkState.NotStarted);

        var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
        panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 260, Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = sb.ToString(), IsTextSelectionEnabled = true } });
        string full; lock (log) full = log.ToString();
        panel.Children.Add(new Expander { Header = "Installation log", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 180, Content = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Text = full, IsTextSelectionEnabled = true } } });
        int retry = jobs.Count(j => j.CanRetry);
        if (retry > 0 && mode == BulkMode.Silent) panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75, Text = "Retry shows each installer's progress window, so it can ask Windows for permission." });
        var dlg = ArDialog("Install finished", panel);
        dlg.CloseButtonText = "Close"; dlg.DefaultButton = ContentDialogButton.Close;
        if (retry > 0) dlg.PrimaryButtonText = $"Retry ({retry})";
        return await dlg.ShowAsync() == ContentDialogResult.Primary;
    }

    static void SaveBulkLog(StringBuilder log)
    {
        try
        {
            string text; lock (log) text = log.ToString();
            if (text.Length == 0) return;
            Directory.CreateDirectory(ReportStore.Folder);
            File.WriteAllText(Path.Combine(ReportStore.Folder, $"bulk-install-{DateTime.Now:yyyyMMdd_HHmmss}.txt"), "Move It bulk install\r\n\r\n" + text);
        }
        catch { }
    }
}
