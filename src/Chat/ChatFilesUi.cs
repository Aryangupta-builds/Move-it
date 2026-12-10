using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace MoveIt;

// Local Chat, files on the laptop (Phase 6C): picker, drag and drop, copied files, progress, accept, cancel, retry. The list lives in memory.
public sealed partial class MainWindow
{
    sealed class ChatFileRow
    {
        public required string Peer, Id;
        public string Name = "", State = "";
        public string? Path;   // set only for a file this laptop sends
        public bool Incoming, OneView;   // OneView (Phase 8D): a picture that is kept sealed and shown once inside Move It
        public long Done, Size;
        public ProgressBar? Bar;
    }
    readonly Dictionary<string, ChatFileRow> chatFileRows = new();
    readonly Dictionary<string, StackPanel> chatFilePanels = new();

    static string ChatSendTemp => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MoveIt-chat-send");

    /// our own temporary files only: old folder archives, and partial downloads untouched for 7 days
    static void CleanChatTemp()
    {
        try
        {
            if (Directory.Exists(ChatSendTemp))
                foreach (var d in Directory.GetDirectories(ChatSendTemp))
                    if (Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(d, true);
            var parts = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat-files", "parts");
            if (Directory.Exists(parts))
                foreach (var f in Directory.GetFiles(parts, "*.part"))
                    if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) File.Delete(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// packs a folder into a temporary .zip. Links and junctions are not followed; their number is returned.
    static (string Zip, int Skipped) ZipChatFolder(string folder)
    {
        var root = new DirectoryInfo(folder);
        var dir = Directory.CreateDirectory(System.IO.Path.Combine(ChatSendTemp, Guid.NewGuid().ToString("N"))).FullName;
        var zip = System.IO.Path.Combine(dir, ChatFiles.SafeName(root.Name + ".zip"));
        int skipped = 0;
        using var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create);
        void Walk(DirectoryInfo d, string prefix)
        {
            foreach (var e in d.EnumerateFileSystemInfos())
                if (e.LinkTarget != null) skipped++;
                else if (e is DirectoryInfo sub) Walk(sub, prefix + sub.Name + "/");
                else System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z, e.FullName, prefix + e.Name);
        }
        Walk(root, "");
        return (zip, skipped);
    }

    void InitChatFiles()
    {
        CleanChatTemp();
        // one notification per device with its own progress and Cancel
        var shown = new HashSet<string>();
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += (_, _) =>
        {
            var now = ChatEngine.TransferProgress();
            foreach (var (peer, part) in now)
            {
                var d = ChatDevices.Get(peer);
                Toasts.FileProgress(peer, d == null ? "a device" : d.Nickname.Length > 0 ? d.Nickname : d.Name, part, shown.Add(peer));
            }
            foreach (var peer in shown.Where(p => !now.ContainsKey(p)).ToList()) { shown.Remove(peer); Toasts.FileProgressOff(peer); }
        };
        timer.Start();
        Toasts.CancelFilesRequested += peer => DispatcherQueue.TryEnqueue(async () => await ChatEngine.CancelPeerFiles(peer));
        ChatEngine.FileChanged += (peer, id, name, done, size, state) => DispatcherQueue.TryEnqueue(() =>
    {
        var key = peer + "/" + id;
        if (!chatFileRows.TryGetValue(key, out var r))
        {
            if (state is not ("offered" or "waiting")) return;
            chatFileRows[key] = r = new ChatFileRow { Peer = peer, Id = id, Incoming = state == "offered", Path = ChatEngine.OutPath(id), OneView = ChatEngine.IsOneViewFile(peer, id) };
            if (r.Incoming) Toasts.ChatInfo(r.OneView ? "A one-view picture is offered to you" : "A file is offered to you", "Open Local Chat to accept or decline it.");
        }
        var redraw = r.State != state;
        if (name.Length > 0) r.Name = name;
        if (state is not ("cancelled" or "failed")) { r.Done = done; r.Size = size; }
        r.State = state;
        if (redraw) DrawChatFiles(peer);
        else if (r.Bar != null) r.Bar.Value = r.Size > 0 ? 100.0 * r.Done / r.Size : 0;
    });
    }

    static string ChatFileSize(long n) => n < 1024 ? n + " B" : n < 1L << 20 ? (n / 1024.0).ToString("0.#") + " KB" : n < 1L << 30 ? (n / 1048576.0).ToString("0.#") + " MB" : (n / 1073741824.0).ToString("0.##") + " GB";

    Button ChatFileButton(string text, Func<Task> act)
    {
        var b = new Button { Content = text, Style = ChatRes("MiButton") };
        b.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("File", ex.Message); } };
        return b;
    }

    static readonly string[] ChatHostTimes = { "Until this transfer finishes", "15 minutes", "30 minutes", "1 hour", "2 hours", "Until I stop it" };
    static readonly int[] ChatHostMinutes = { -1, 15, 30, 60, 120, 0 };
    static string ChatHostFile => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat-send-time.txt");
    static int ChatHostDefault()   // -1 = ask every time
    {
        try { if (int.TryParse(File.ReadAllText(ChatHostFile), out var i) && i >= 0 && i < ChatHostTimes.Length) return i; } catch { }
        return -1;
    }

    /// shows a list; returns the chosen index, or -1 when cancelled (or another dialog is open)
    async Task<int> PickChatTime(string title, string[] items, int selected)
    {
        if (dialogOpen) return -1;
        dialogOpen = true;
        try
        {
            var combo = new ComboBox { ItemsSource = items, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch };
            var r = await new ContentDialog { Title = title, Content = combo, PrimaryButtonText = "OK", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            return r == ContentDialogResult.Primary ? combo.SelectedIndex : -1;
        }
        finally { dialogOpen = false; }
    }

    /// false = the person cancelled. A hosting time that is already running is never changed here.
    async Task<bool> AskChatHostTime()
    {
        if (ChatEngine.BackgroundActive && ChatEngine.BackgroundUntil != 1) return true;
        var i = ChatHostDefault();
        if (i < 0) i = await PickChatTime("Keep hosting for how long?", ChatHostTimes, 0);
        if (i < 0) return false;
        if (ChatHostMinutes[i] >= 0 && !ChatEngine.StartBackground(ChatHostMinutes[i], out var err)) { await Msg("Could not start", err); return false; }
        return true;
    }

    async Task OfferChatFiles(string peer, IEnumerable<string> paths)
    {
        if (!await AskChatHostTime()) return;
        foreach (var item in paths.ToList())
        {
            var p = item;
            if (Directory.Exists(item))
            {
                var (zip, skipped) = await Task.Run(() => ZipChatFolder(item));
                p = zip;
                if (skipped > 0) await Msg("Folder", skipped + " links inside the folder are not included.");
            }
            if (await ChatEngine.OfferFile(peer, p) is { } err) { await Msg("File not sent", err); return; }
        }
    }

    async Task OfferChatItems(string peer, DataPackageView data)
    {
        if (!data.Contains(StandardDataFormats.StorageItems)) { await Msg("No files", "Copy or drag files or folders."); return; }
        var files = (await data.GetStorageItemsAsync()).Where(f => !string.IsNullOrEmpty(f.Path)).Select(f => f.Path).ToList();
        if (files.Count == 0) { await Msg("No files", "These items have no location on this laptop."); return; }
        await OfferChatFiles(peer, files);
    }

    void AddChatFiles(StackPanel card, ChatDevice d)
    {
        var list = new StackPanel { Spacing = 8 };
        chatFilePanels[d.Id] = list;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(ChatFileButton("Send files", async () =>
        {
            var p = Init(new FileOpenPicker()); p.FileTypeFilter.Add("*");
            await OfferChatFiles(d.Id, (await p.PickMultipleFilesAsync()).Select(f => f.Path));
        }));
        row.Children.Add(ChatFileButton("Send folder", async () =>
        {
            var p = Init(new FolderPicker()); p.FileTypeFilter.Add("*");
            if (await p.PickSingleFolderAsync() is { } folder) await OfferChatFiles(d.Id, new[] { folder.Path });
        }));
        row.Children.Add(ChatFileButton("Send copied files", () => OfferChatItems(d.Id, Clipboard.GetContent())));
        row.Children.Add(ChatFileButton("Send one-view picture", async () =>
        {
            var p = Init(new FileOpenPicker());
            foreach (var e in new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" }) p.FileTypeFilter.Add(e);
            if (await p.PickSingleFileAsync() is not { } pic) return;
            if (!await AskChatHostTime()) return;
            if (await ChatEngine.OfferOneViewImage(d.Id, pic.Path) is { } err) await Msg("Picture not sent", err);
        }));
        var hosting = ChatFileButton("Default hosting time", async () =>
        {
            var i = await PickChatTime("When I send files", ChatHostTimes.Prepend("Ask every time").ToArray(), ChatHostDefault() + 1);
            if (i >= 0) File.WriteAllText(ChatHostFile, (i - 1).ToString());
        });
        card.AllowDrop = true;
        card.DragOver += (_, e) => { if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy; };
        card.Drop += async (_, e) => { try { await OfferChatItems(d.Id, e.DataView); } catch (Exception ex) { await Msg("File not sent", ex.Message); } };
        card.Children.Add(list); card.Children.Add(row); card.Children.Add(hosting);
        DrawChatFiles(d.Id);
    }

    void DrawChatFiles(string peer)
    {
        if (!chatFilePanels.TryGetValue(peer, out var list)) return;
        list.Children.Clear();
        // one-view pictures that wait to be opened (they stay after a restart; they are sealed on disk)
        foreach (var m in ChatOneViewFiles.List(peer))
            if (!chatFileRows.ContainsKey(peer + "/" + m.Id))
                chatFileRows[peer + "/" + m.Id] = new ChatFileRow { Peer = peer, Id = m.Id, Name = m.Name, State = "received", Incoming = true, OneView = true, Done = m.Size, Size = m.Size };
        foreach (var r in chatFileRows.Values.Where(x => x.Peer == peer).ToList())
        {
            var box = new StackPanel { Spacing = 4 };
            var waitingToOpen = r.OneView && r.Incoming && r.State == "received" && ChatOneViewFiles.Exists(peer, r.Id);
            var state = r.State switch { "offered" => r.OneView ? "wants to send you a one-view picture" : "wants to send you this file", "waiting" => "waiting for the other device to accept", "received" when r.OneView => waitingToOpen ? "kept sealed, waiting to be opened" : "opened or expired: erased", _ => r.State };
            var type = System.IO.Path.GetExtension(r.Name).TrimStart('.').ToUpperInvariant();
            box.Children.Add(new TextBlock { Text = r.Name, TextWrapping = TextWrapping.Wrap });
            box.Children.Add(new TextBlock { Text = (r.Incoming ? "From this device · " : "From this laptop · ") + (r.OneView ? "ONE-VIEW · " : "") + (type.Length > 0 ? type + " · " : "") + ChatFileSize(r.Size) + " · " + state, Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
            var active = r.State is "offered" or "waiting" or "receiving" or "sending";
            r.Bar = r.State is "receiving" or "sending" ? new ProgressBar { Maximum = 100, Value = r.Size > 0 ? 100.0 * r.Done / r.Size : 0 } : null;
            if (r.Bar != null) box.Children.Add(r.Bar);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (r.Incoming && r.State is "offered" or "receiving" or "failed")
                buttons.Children.Add(ChatFileButton(r.State == "offered" ? "Accept" : "Resume", async () => { if (await ChatEngine.AcceptFile(peer, r.Id) is { } err) await Msg("File not received", err); }));
            if (active) buttons.Children.Add(ChatFileButton(r.State == "offered" ? "Decline" : "Cancel", () => ChatEngine.CancelFile(peer, r.Id)));
            if (!r.Incoming && r.State is "cancelled" or "failed" && r.Path is { } path)
                buttons.Children.Add(ChatFileButton("Retry", async () =>
                {
                    if (await ChatEngine.OfferFile(peer, path) is { } err) { await Msg("File not sent", err); return; }   // the old row stays
                    await ChatEngine.CancelFile(peer, r.Id); chatFileRows.Remove(peer + "/" + r.Id); DrawChatFiles(peer);
                }));
            if (waitingToOpen)
            {
                buttons.Children.Add(ChatFileButton("Open (once)", async () => { await OpenOneViewImage(peer, r.Id); DrawChatFiles(peer); }));
                buttons.Children.Add(ChatFileButton("Erase without opening", async () =>
                {
                    if (!await Confirm("Erase this picture?", "It is erased from this laptop without being opened. The sender's copy is not affected.", "Erase", "Cancel")) return;
                    ChatOneViewFiles.Delete(peer, r.Id); DrawChatFiles(peer);
                }));
            }
            else if (r.State == "received" && !r.OneView)
                buttons.Children.Add(ChatFileButton("Open folder", () => { System.Diagnostics.Process.Start("explorer.exe", "\"" + ChatEngine.ReceivedDir + "\""); return Task.CompletedTask; }));
            box.Children.Add(buttons);
            list.Children.Add(box);
        }
    }
}
