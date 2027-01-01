using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// File Explorer starts MoveIt.exe with the chosen paths, in one of two ways:
//   "Send to > Move It"    all paths in one start -> the question "which device?" (QueueShared)
//   "Share with MOVE IT"   the right-click entry (installer.iss): --share and ONE path, one start per selected item -> the sharing panel (QueueShare)
//   "Organize this folder" (Phase 10) --organize and ONE folder -> the Folder Organizer with that folder already chosen (QueueOrganize). Nothing is moved until the person previews and presses "Sort now".
//   "Sync Selected Folders" (Upgrade Phase 3) --sync [--synccount N | --synctoolong] and the folders -> the Sync Setup page (QueueSync, SyncGroupUi.cs). Nothing syncs until the person reviews and confirms.
//   Windows Share (Store edition, ShareTargetIntake.cs): the shared files arrive as paths; they are treated exactly like "Send to > Move It".
// If Move It already runs, the new process hands the paths to it over a pipe that only this Windows user can open. Nothing is sent by itself.
static class ShellShare
{
    public const string ShareSwitch = "--share";
    public const string WakeSwitch = "--wake";   // a second start without files: "bring your window forward" (it may be hidden in the tray, where no window can be found by title)
    public const string SyncSwitch = "--sync";            // "Sync Selected Folders": the selected folders, opens the Sync Setup page
    public const string SyncCountSwitch = "--synccount";   // followed by how many items Explorer selected, so a lost or invalid item is noticed instead of silently ignored
    public const string SyncTooLongSwitch = "--synctoolong";   // the selection did not fit on a command line: the setup page opens empty and asks the person to add the folders
    public const string OrganizeSwitch = "--organize";   // "Organize this folder": one folder, opens the Folder Organizer on it
    public static string[] Injected = Array.Empty<string>();   // paths that did not come on the command line (Windows Share, Store edition)
    public const string LocalSwitch = "--local", GlobalSwitch = "--global";   // "Share with MOVE IT > Locally / Globally": which link to make straight away
    public static string Mode(string[] args) => args.Contains(OrganizeSwitch) ? "organize" : args.Contains(SyncSwitch) ? "sync" : args.Contains(GlobalSwitch) ? "global" : args.Contains(LocalSwitch) ? "local" : "";
    static string PipeName => "MoveIt.Share." + Process.GetCurrentProcess().SessionId;

    // what arrived before the window existed (several items right-clicked while Move It was closed)
    static readonly object gate = new();
    static readonly List<(string[] Paths, bool Share, string Mode, int Declared)> early = new();
    static MainWindow? window;
    static bool earlyWake;   // a wake that arrived before the window existed

    // 0 = Explorer did not say how many (one start per item), -1 = too many to pass, N = N items were selected
    public static int SyncDeclared(string[] args)
    {
        if (args.Contains(SyncTooLongSwitch)) return -1;
        int i = Array.IndexOf(args, SyncCountSwitch);
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var n) && n > 0 && n < 100000 ? n : 0;
    }

    public static string[] Paths(string[] args) =>
        args.Skip(1).Where(a => Path.IsPathFullyQualified(a) && !a.StartsWith(@"\\.\") && (File.Exists(a) || Directory.Exists(a))).ToArray();

    // true when the running Move It got the message (it then brings its own window forward)
    public static bool Forward(string[] paths, bool share, string mode = "", int declared = 0) =>
        Send(mode == "sync" ? SyncMessage(paths, declared) : mode == "organize" ? paths.Prepend(OrganizeSwitch).ToArray() : share ? paths.Prepend(mode == "global" ? GlobalSwitch : mode == "local" ? LocalSwitch : ShareSwitch).Prepend(ShareSwitch).ToArray() : paths, 20000);   // many selected items queue here one after the other

    static string[] SyncMessage(string[] paths, int declared)
    {
        var m = new List<string> { SyncSwitch };
        if (declared < 0) m.Add(SyncTooLongSwitch); else if (declared > 0) { m.Add(SyncCountSwitch); m.Add(declared.ToString()); }
        m.AddRange(paths);
        return m.ToArray();
    }

    // a plain second start: ask the running Move It to show its window (also when it sits in the tray)
    public static bool Wake() => Send(new[] { WakeSwitch }, 5000);

    static bool Send(string[] message, int waitMs)
    {
        try
        {
            using var p = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            p.Connect(waitMs);
            JsonSerializer.Serialize(p, message, AppJson.Default.StringArray);
            return true;
        }
        catch { return false; }
    }

    // starts as soon as this process owns the single-instance lock, before the window is built
    public static void Listen() => _ = Task.Run(async () =>
    {
        while (true)
        {
            try
            {
                using var p = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await p.WaitForConnectionAsync();
                using var limit = new CancellationTokenSource(5000);
                var got = await JsonSerializer.DeserializeAsync(p, AppJson.Default.StringArray, limit.Token) ?? Array.Empty<string>();
                if (got.Contains(WakeSwitch)) { ShowRunning(); continue; }
                if (got.Contains(SyncSwitch))   // existing folders only: files in the selection are counted as left out by the setup page
                {
                    var dirs = Paths(got.Prepend("").ToArray()).Where(Directory.Exists).ToArray();
                    Deliver(dirs, false, "sync", SyncDeclared(got));
                    continue;
                }
                if (got.Contains(OrganizeSwitch))   // one existing folder only: anything else is ignored
                {
                    var one = Paths(got.Prepend("").ToArray()).Where(Directory.Exists).Take(1).ToArray();
                    if (one.Length > 0) Deliver(one, false, "organize", 0);
                    continue;
                }
                bool share = got.Contains(ShareSwitch);
                var paths = Paths(got.Prepend("").ToArray());
                if (paths.Length > 0 || share) Deliver(paths, share, Mode(got), 0);
            }
            catch { await Task.Delay(500); }
        }
    });

    // runs in the listener: show the window now, or when it exists
    static void ShowRunning()
    {
        lock (gate)
        {
            if (window == null) earlyWake = true;
            else { var w = window; w.DispatcherQueue.TryEnqueue(() => w.WakeUp()); }
        }
    }

    static void Deliver(string[] paths, bool share, string mode, int declared)
    {
        lock (gate)
        {
            if (window == null) early.Add((paths, share, mode, declared));
            else Post(window, paths, share, mode, declared);
        }
    }

    public static void Attach(MainWindow w)
    {
        lock (gate)
        {
            window = w;
            if (earlyWake) { earlyWake = false; w.DispatcherQueue.TryEnqueue(() => w.WakeUp()); }
            foreach (var (paths, share, mode, declared) in early) Post(w, paths, share, mode, declared);
            early.Clear();
        }
    }

    static void Post(MainWindow w, string[] paths, bool share, string mode, int declared) =>
        w.DispatcherQueue.TryEnqueue(() => { if (mode == "sync") w.QueueSync(paths, declared); else if (mode == "organize") w.QueueOrganize(paths); else if (share) w.QueueShare(paths, mode); else w.QueueShared(paths); });
}

public sealed partial class MainWindow
{
    // a second start of Move It asked this one to come forward: leave the tray, un-minimize, activate
    public void WakeUp()
    {
        try { if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op && op.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) op.Restore(); } catch { }
        ShowFromTray();
    }

    readonly List<string> sharedPaths = new();
    bool askingShared;
    Action<IReadOnlyList<string>>? phoneAdd;   // set while the PC to Phone page is open

    public async void QueueShared(IReadOnlyList<string> paths)
    {
        try
        {
            ShowFromTray();
            if (phoneAdd != null) { phoneAdd(paths); return; }
            if (current == SendPickPage) { foreach (var p in paths) SpAdd(p); RenderSendPick(); return; }   // "Send to > Move It" while the file list is open: it joins the list
            sharedPaths.AddRange(paths);
            if (askingShared) return;   // the open question covers these files too
            askingShared = true;
            for (int i = 0; i < 100 && RootGrid.XamlRoot == null; i++) await Task.Delay(100);   // first launch: the window is still loading
            if (Sending) { sharedPaths.Clear(); await Msg("A transfer is running", "Send these files after it finishes."); return; }
            if (dialogOpen)   // another Move It page or question is in the way
            {
                sharedPaths.Clear();
                await new MiDialog { Title = "Close the current page first", Content = "Then use Send to > Move It again.", CloseButtonText = "OK", XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
                return;
            }
            dialogOpen = true;
            ContentDialogResult answer;
            try { answer = await new MiDialog
            {
                Title = $"Send {sharedPaths.Count} item(s)", Content = "Which device receives them?",
                PrimaryButtonText = "Windows laptop", SecondaryButtonText = "Android phone", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary, XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync(); }
            finally { dialogOpen = false; }
            if (answer == ContentDialogResult.Primary)
            {
                ModeRadio.SelectedIndex = 1;   // several files and folders
                foreach (var p in sharedPaths) AddItem(p, Directory.Exists(p));
                RefreshItemsUi();
                sharedPaths.Clear();
                if (targetIp.Length > 0 && current == SendPage) ResetSendView();   // a laptop is already connected
                else TxToLaptop_Click(this, new RoutedEventArgs());
            }
            else if (answer == ContentDialogResult.Secondary) TxToPhone_Click(this, new RoutedEventArgs());   // the page takes sharedPaths
            else sharedPaths.Clear();
        }
        catch (Exception) { sharedPaths.Clear(); await Msg("Could not add the files", "Close the open message and try again, or drag the files into Move It."); }
        finally { askingShared = false; }
    }

    string? organizeStart;   // the folder "Organize this folder" came with; the Folder Organizer takes it once when it opens (FolderToolsUi.cs)

    // "Organize this folder": opens the Folder Organizer with that folder chosen. Choosing is all that happens: the person still previews and presses "Sort now".
    public async void QueueOrganize(IReadOnlyList<string> paths)
    {
        try
        {
            ShowFromTray();
            for (int i = 0; i < 100 && RootGrid.XamlRoot == null; i++) await Task.Delay(100);   // first launch: the window is still loading
            var folder = paths.FirstOrDefault(Directory.Exists);
            if (folder == null) { Toasts.Notify("Could not open the folder", "It was moved or deleted, or it is not a folder."); return; }
            if (Sending || dialogOpen || toolBusy) { Toasts.Notify("Close the current page first", "Then use Organize this folder again."); return; }
            organizeStart = folder;
            FolderTools_Click(this, new RoutedEventArgs());
        }
        catch (Exception) { organizeStart = null; Toasts.Notify("Could not open the Folder Organizer", "Open it from Settings > Tools and choose the folder there."); }
    }

    // Windows Share gave Move It items that are not real files on this PC (a cloud-only or virtual item): say so instead of silently dropping them
    public async void TellShareSkipped(int n)
    {
        for (int i = 0; i < 100 && RootGrid.XamlRoot == null; i++) await Task.Delay(100);
        await Msg("Some items could not be added", n + " shared item(s) are not files or folders on this PC (for example cloud-only items), so Move It cannot send them. Make them available offline first, then share them again.");
    }

    readonly List<string> explorerPaths = new();
    int explorerRound;
    string explorerMode = "";   // "local" / "global": the person chose Locally or Globally in the right-click menu

    // "Share with MOVE IT": opens the sharing panel (ExplorerPanel.cs) with the selected items already in the list
    public async void QueueShare(IReadOnlyList<string> paths, string mode = "")
    {
        try
        {
            ShowFromTray();
            explorerPaths.AddRange(paths);
            if (mode.Length > 0) explorerMode = mode;
            int round = ++explorerRound;
            await Task.Delay(600);   // one start per selected item: wait until they stop arriving, then draw the page once
            for (int i = 0; i < 100 && RootGrid.XamlRoot == null; i++) await Task.Delay(100);   // first launch: the window is still loading
            if (round != explorerRound) return;
            var got = explorerPaths.ToList(); explorerPaths.Clear();
            if (got.Count == 0) { await Msg("Could not open the selection", "The selected items were moved or deleted, or cannot be shared."); return; }
            await OpenExplorerPanel(got);
            var go = explorerMode; explorerMode = "";
            if (go.Length > 0 && current == ExplorerPage) ExShareLink(go == "global" ? ShareRoute.GlobalLink : ShareRoute.LocalLink);   // the link is made at once; the panel stays behind it (Back)
        }
        catch (Exception) { explorerPaths.Clear(); await Msg("Could not add the files", "Close the open message and try again, or drag the files into Move It."); }
    }
}
