using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;

namespace MoveIt;

// Local Chat, files on the laptop (Phase 6C; bubbles in Phase 4b): picker, drag and drop, copied files, progress, accept, cancel, retry, Open, Save. The list lives in memory.
// Every file is a bubble aligned by sender: a picture is a thumbnail (click = large viewer), any other file a card with a type icon, name and size.
// A one-view picture is never shown as a thumbnail.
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
        public long Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();   // when this laptop first heard of the file: the time in the bubble
        public BitmapImage? Thumb;      // a small picture for the bubble (never for a one-view picture)
        public double ThumbRatio = 1;   // height / width of the thumbnail
        public bool ThumbTried;
        public BitmapImage? Preview;    // first page of a PDF, or a frame / first page of a video or Office file (never for a one-view picture)
        public int Pages;               // page count of a PDF
        public bool PreviewTried;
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
                Toasts.FileProgress(peer, d == null ? "a device" : ChatProfiles.NameOf(d), part, shown.Add(peer));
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
            if (r.Incoming) Toasts.ChatInfo(r.OneView ? "A one-view picture is offered to you" : "A file is offered to you", "Open Local Chat to see it.");
        }
        var redraw = r.State != state;
        if (name.Length > 0) r.Name = name;
        if (state is not ("cancelled" or "failed")) { r.Done = done; r.Size = size; }
        r.State = state;
        // a photo is fetched at once (up to 25 MB); saving it stays the person's choice
        if (redraw && r.Incoming && state == "offered" && ChatIsImage(r.Name) && size is > 0 and <= 25 * 1024 * 1024) _ = ChatEngine.AcceptFile(peer, id);
        if (redraw) DrawChatFiles(peer);
        else if (r.Bar != null) r.Bar.Value = r.Size > 0 ? 100.0 * r.Done / r.Size : 0;
    });
    }

    static string ChatFileSize(long n) => n < 1024 ? n + " B" : n < 1L << 20 ? (n / 1024.0).ToString("0.#") + " KB" : n < 1L << 30 ? (n / 1048576.0).ToString("0.#") + " MB" : (n / 1073741824.0).ToString("0.##") + " GB";

    Button ChatFileButton(string text, Func<Task> act)
    {
        var b = new Button { Content = text, Style = ChatRes("MiButton") };
        b.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("File", Plain.Why(ex)); } };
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
            var r = await new MiDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = title, Content = combo, PrimaryButtonText = "OK", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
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
        card.Drop += async (_, e) => { try { await OfferChatItems(d.Id, e.DataView); } catch (Exception ex) { await Msg("File not sent", Plain.Why(ex)); } };
        card.Children.Add(list); card.Children.Add(row); card.Children.Add(hosting);
        DrawChatFiles(d.Id);
    }

    // ---------- bubbles (Phase 4b) ----------
    static readonly HashSet<string> ChatPictureKinds = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".heif", ".tif", ".tiff" };
    static readonly HashSet<string> ChatRiskyKinds = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".bat", ".cmd", ".msi", ".msix", ".scr", ".vbs", ".js", ".ps1", ".jar", ".com", ".lnk", ".hta", ".reg", ".dll", ".apk" };
    static bool ChatIsImage(string name) => ChatPictureKinds.Contains(System.IO.Path.GetExtension(name));

    /// the newest received file with this name (a repeat is saved as "name (2)") and the same size
    static string? ChatReceivedFile(ChatFileRow r)
    {
        try
        {
            var dir = ChatEngine.ReceivedDir;
            if (!Directory.Exists(dir)) return null;
            var safe = ChatFiles.SafeName(r.Name);
            var ext = System.IO.Path.GetExtension(safe);
            var body = safe[..^ext.Length];
            var rx = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(body) + @"( \(\d+\))?" + System.Text.RegularExpressions.Regex.Escape(ext) + "$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return new DirectoryInfo(dir).GetFiles().Where(f => rx.IsMatch(f.Name) && f.Length == r.Size).OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).FirstOrDefault();
        }
        catch { return null; }
    }

    /// the file of a bubble on this laptop: the received file, or the original that this laptop sent
    static string? ChatFilePath(ChatFileRow r)
    {
        var p = r.Incoming ? (r.State == "received" ? ChatReceivedFile(r) : null) : r.Path;
        return p != null && File.Exists(p) ? p : null;
    }

    static async Task<BitmapImage?> ChatBitmapFrom(byte[] bytes, int decodeWidth)
    {
        using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var w = new Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0))) { w.WriteBytes(bytes); await w.StoreAsync(); w.DetachStream(); }
        ms.Seek(0);
        var bi = new BitmapImage { DecodePixelWidth = decodeWidth };
        await bi.SetSourceAsync(ms);
        return bi;
    }

    async Task LoadChatThumb(ChatFileRow r, string path)
    {
        r.ThumbTried = true;
        try
        {
            if (new FileInfo(path).Length > 40L << 20) return;   // a very large picture is not decoded for a thumbnail
            var bytes = await Task.Run(() => File.ReadAllBytes(path));
            var bi = await ChatBitmapFrom(bytes, 520);
            if (bi == null || bi.PixelWidth <= 0) return;
            r.Thumb = bi; r.ThumbRatio = (double)bi.PixelHeight / bi.PixelWidth;
            DrawChatFiles(r.Peer);
        }
        catch { }
    }

    // Previews of other files. PDF: Windows' own PDF renderer (first page, page count). Video and Office files: the Windows thumbnail, only for this short list of kinds. Nothing else is opened or decoded,
    // and never a risky kind (programs, scripts). A password-protected or damaged file simply gets no preview.
    static readonly HashSet<string> ChatShellPreviewKinds = new(StringComparer.OrdinalIgnoreCase) { ".docx", ".xlsx", ".pptx", ".doc", ".xls", ".ppt", ".odt", ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".wmv" };
    static bool ChatPreviewable(string name) { var e = System.IO.Path.GetExtension(name); return e.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || ChatShellPreviewKinds.Contains(e); }

    async Task LoadChatPreview(ChatFileRow r, string path)
    {
        r.PreviewTried = true;
        try
        {
            if (new FileInfo(path).Length > 300L << 20) return;
            var file = await StorageFile.GetFileFromPathAsync(path);
            BitmapImage? bi = null;
            if (System.IO.Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
                r.Pages = (int)pdf.PageCount;
                using var page = pdf.GetPage(0);
                using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ms, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = 520 });
                ms.Seek(0);
                bi = new BitmapImage();
                await bi.SetSourceAsync(ms);
            }
            else
            {
                using var th = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 520);
                if (th != null && th.Type == ThumbnailType.Image && th.Size > 0) { bi = new BitmapImage(); await bi.SetSourceAsync(th); }
            }
            if (bi != null) r.Preview = bi;
            DrawChatFiles(r.Peer);
        }
        catch { }
    }

    async Task ChatOpenFile(ChatFileRow r)
    {
        var path = ChatFilePath(r);
        if (path == null) { await Msg("File", "The file is not on this laptop any more."); return; }
        if (ChatRiskyKinds.Contains(System.IO.Path.GetExtension(path))) { await Msg("File", "For safety Move It does not open this kind of file. Use Save, and open it yourself if you trust it."); return; }
        var ok = await Windows.System.Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path));
        if (!ok) await Msg("File", "No app on this laptop can open this kind of file. Use Save instead.");
    }

    async Task ChatSaveFile(ChatFileRow r)
    {
        var src = ChatFilePath(r);
        if (src == null) { await Msg("File", "The file is not on this laptop any more."); return; }
        var ext = System.IO.Path.GetExtension(r.Name);
        var p = Init(new FileSavePicker());
        p.SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(ChatFiles.SafeName(r.Name));
        p.FileTypeChoices.Add(ext.Length > 0 ? ext.TrimStart('.').ToUpperInvariant() + " file" : "File", new List<string> { ext.Length > 0 ? ext : "." });
        if (await p.PickSaveFileAsync() is not { } to) return;
        await Task.Run(() => File.Copy(src, to.Path, true));
        Toasts.ChatInfo("Saved", to.Path);
    }

    static void ChatShowInFolder(string path)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
    }

    Grid? chatViewer;
    Microsoft.UI.Xaml.Controls.MediaPlayerElement? chatViewerVideo;
    /// closes the full-window viewer (Esc, the X button and the mouse Back button also come here); a playing video is stopped first
    void CloseChatViewer()
    {
        if (chatViewer == null) return;
        try { if (chatViewerVideo != null) { chatViewerVideo.MediaPlayer?.Pause(); chatViewerVideo.Source = null; } } catch { }
        chatViewerVideo = null;
        RootGrid.Children.Remove(chatViewer); chatViewer = null;
    }

    static readonly HashSet<string> ChatVideoKinds = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".wmv", ".webm" };
    static bool ChatIsVideo(string name) => ChatVideoKinds.Contains(System.IO.Path.GetExtension(name));

    /// the type badge of a file card: PDF red, Word-like blue, sheets green, slides amber, anything else grey
    static (string Label, string Color) ChatBadgeOf(string name)
    {
        var e = System.IO.Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        var label = e.Length == 0 ? "FILE" : e.Length > 4 ? e.Substring(0, 4) : e;
        var color = e switch
        {
            "PDF" => "#E5484D",
            "DOC" or "DOCX" or "ODT" or "RTF" or "TXT" => "#2E8BD6",
            "XLS" or "XLSX" or "CSV" or "ODS" => "#1FA855",
            "PPT" or "PPTX" or "KEY" or "ODP" => "#E8A33A",
            "ZIP" or "RAR" or "7Z" => "#8E6B3E",
            "MP4" or "MKV" or "MOV" or "AVI" or "WEBM" or "M4V" or "WMV" => "#6B5CE0",
            "MP3" or "WAV" or "FLAC" or "M4A" or "OGG" => "#E5703A",
            _ => "#6B7780"
        };
        return (label, color);
    }

    /// a larger first page / frame for the viewer (the bubble keeps a small one)
    async Task<BitmapImage?> ChatBigPreview(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (System.IO.Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
                using var page = pdf.GetPage(0);
                using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ms, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = 1400 });
                ms.Seek(0);
                var bi = new BitmapImage(); await bi.SetSourceAsync(ms); return bi;
            }
            using var th = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 1200);
            if (th != null && th.Type == ThumbnailType.Image && th.Size > 0) { var bi = new BitmapImage(); await bi.SetSourceAsync(th); return bi; }
        }
        catch { }
        return null;
    }

    /// what pressing a file in the conversation does: a picture, a video and a document with a preview open in Move It's own viewer; anything else opens in its own app
    Task ChatOpenAny(ChatFileRow r)
    {
        if (!r.OneView && (ChatIsImage(r.Name) || ChatIsVideo(r.Name) || r.Preview != null)) return ShowChatPicture(r);
        return ChatOpenFile(r);
    }

    /// the full-window viewer. Pictures and videos of the conversation can be stepped through (arrow keys or the side buttons). A picture: mouse wheel = zoom, drag = move, double click = zoom in / out.
    /// A video plays in place with the usual controls. A PDF or Office document shows its first page, with Open for the whole file. Esc, X, a click on the empty space = close. Save only for a received file.
    async Task ShowChatPicture(ChatFileRow first)
    {
        if (chatViewer != null) return;
        var path0 = ChatFilePath(first);
        if (path0 == null) { await Msg("File", "The file is not on this laptop any more."); return; }

        // the pictures and videos that can be stepped through, oldest first (a one-view picture never joins them)
        var strip = new List<ChatFileRow>();
        if (!first.OneView && (ChatIsImage(first.Name) || ChatIsVideo(first.Name)))
            strip = chatFileRows.Values.Where(x => x.Peer == first.Peer && !x.OneView && (ChatIsImage(x.Name) || ChatIsVideo(x.Name)) && ChatFilePath(x) != null).OrderBy(x => x.Ts).ToList();
        if (strip.Count == 0) strip.Add(first);
        int at = Math.Max(0, strip.IndexOf(first));
        var cur = first;

        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var soft = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 255, 255, 255));
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var stage = new Grid { Padding = new Thickness(0, 64, 0, 12) };

        Button Round(string glyph, string name, Func<Task> act, double size = 40, byte fill = 0)
        {
            var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Width = size, Height = size, Padding = new Thickness(0), CornerRadius = new CornerRadius(size / 2), Background = fill == 0 ? clear : new SolidColorBrush(Windows.UI.Color.FromArgb(fill, 255, 255, 255)), Foreground = white, BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(b, name); ToolTipService.SetToolTip(b, name);
            b.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("File", Plain.Why(ex)); } };
            return b;
        }

        // top bar: name and who / when on the left, "3 / 12" and the actions on the right
        var titleText = new TextBlock { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = white, TextTrimming = TextTrimming.CharacterEllipsis };
        var subText = new TextBlock { FontSize = 12, Foreground = soft, TextTrimming = TextTrimming.CharacterEllipsis };
        var posText = new TextBlock { FontSize = 12, Foreground = soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; names.Children.Add(titleText); names.Children.Add(subText);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var save = Round("\uE896", "Save", () => ChatSaveFile(cur));
        var openOut = Round("\uE8A7", "Open in another app", () => ChatOpenFile(cur));
        var close = Round("\uE711", "Close (Esc)", () => { CloseChatViewer(); return Task.CompletedTask; });
        actions.Children.Add(save); actions.Children.Add(openOut); actions.Children.Add(close);
        var bar = new Grid { Height = 60, Padding = new Thickness(16, 0, 12, 0), ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Top };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(names, 0); Grid.SetColumn(posText, 1); Grid.SetColumn(actions, 2);
        bar.Children.Add(names); bar.Children.Add(posText); bar.Children.Add(actions);

        Button prev = null!, next = null!;
        Task Step(int d)
        {
            var to = at + d; if (to < 0 || to >= strip.Count) return Task.CompletedTask;
            at = to; return Load(strip[at]);
        }
        prev = Round("\uE76B", "Previous", () => Step(-1), 46, 0x26); prev.HorizontalAlignment = HorizontalAlignment.Left; prev.VerticalAlignment = VerticalAlignment.Center; prev.Margin = new Thickness(16, 0, 0, 0);
        next = Round("\uE76C", "Next", () => Step(1), 46, 0x26); next.HorizontalAlignment = HorizontalAlignment.Right; next.VerticalAlignment = VerticalAlignment.Center; next.Margin = new Thickness(0, 0, 16, 0);

        Grid ZoomHost(BitmapImage bi, string label, bool document)
        {
            var img = new Image { Source = bi, Stretch = Stretch.Uniform, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5) };
            var tf = new CompositeTransform(); img.RenderTransform = tf;
            AutomationProperties.SetName(img, label);
            var host = new Grid { Background = clear, Padding = new Thickness(72, 0, 72, 0) };
            host.Children.Add(img);
            host.SizeChanged += (_, e) => host.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            void Limit() { var mx = host.ActualWidth * (tf.ScaleX - 1) / 2; var my = host.ActualHeight * (tf.ScaleY - 1) / 2; tf.TranslateX = Math.Clamp(tf.TranslateX, -mx, mx); tf.TranslateY = Math.Clamp(tf.TranslateY, -my, my); }
            void Zoom(double to) { to = Math.Clamp(to, 1, 8); tf.ScaleX = tf.ScaleY = to; Limit(); }
            host.PointerWheelChanged += (_, e) => { var d = e.GetCurrentPoint(host).Properties.MouseWheelDelta; Zoom(tf.ScaleX * (d > 0 ? 1.15 : 1 / 1.15)); e.Handled = true; };
            host.DoubleTapped += (_, e) => { if (tf.ScaleX > 1) { tf.TranslateX = tf.TranslateY = 0; Zoom(1); } else Zoom(2.5); e.Handled = true; };
            host.Tapped += (_, e) => { if (!ReferenceEquals(e.OriginalSource, img) && tf.ScaleX <= 1) CloseChatViewer(); };   // the empty space around the picture closes the viewer; the picture itself does not
            Windows.Foundation.Point? last = null;
            host.PointerPressed += (_, e) => { if (tf.ScaleX > 1) { last = e.GetCurrentPoint(host).Position; host.CapturePointer(e.Pointer); } };
            host.PointerMoved += (_, e) => { if (last is { } l) { var q = e.GetCurrentPoint(host).Position; tf.TranslateX += q.X - l.X; tf.TranslateY += q.Y - l.Y; last = q; Limit(); } };
            host.PointerReleased += (_, e) => { last = null; host.ReleasePointerCaptures(); };
            host.PointerCanceled += (_, _) => last = null;
            if (document)
            {
                var go = new Button { Content = "Open the whole file", CornerRadius = new CornerRadius(20), Padding = new Thickness(18, 8, 18, 8), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 255, 255, 255)), Foreground = white, BorderThickness = new Thickness(0) };
                var shown = cur; go.Click += async (_, _) => { try { await ChatOpenFile(shown); } catch (Exception ex) { await Msg("File", Plain.Why(ex)); } };
                host.Children.Add(go); img.Margin = new Thickness(0, 0, 0, 48);
            }
            return host;
        }

        async Task Load(ChatFileRow row)
        {
            cur = row;
            try { if (chatViewerVideo != null) { chatViewerVideo.MediaPlayer?.Pause(); chatViewerVideo.Source = null; } } catch { }
            chatViewerVideo = null; stage.Children.Clear();
            var path = ChatFilePath(row);
            titleText.Text = row.OneView ? "One-view picture" : row.Name;
            subText.Text = (row.Incoming ? "Received" : "Sent by you") + "  ·  " + ChatTime(row.Ts) + "  ·  " + ChatFileSize(row.Size);
            posText.Text = strip.Count > 1 ? (at + 1) + " / " + strip.Count : "";
            save.Visibility = row.Incoming ? Visibility.Visible : Visibility.Collapsed;
            prev.Visibility = at > 0 ? Visibility.Visible : Visibility.Collapsed;
            next.Visibility = at < strip.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
            if (path == null) { stage.Children.Add(new TextBlock { Text = "The file is not on this laptop any more.", Foreground = soft, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }); return; }
            if (ChatIsVideo(row.Name) && !row.OneView)
            {
                var player = new Microsoft.UI.Xaml.Controls.MediaPlayerElement { AreTransportControlsEnabled = true, AutoPlay = true, Stretch = Stretch.Uniform, Margin = new Thickness(72, 0, 72, 0) };
                player.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(path));
                AutomationProperties.SetName(player, "Video " + row.Name);
                chatViewerVideo = player; stage.Children.Add(player);
                return;
            }
            if (ChatIsImage(row.Name))
            {
                BitmapImage? bi = null;
                try { bi = await ChatBitmapFrom(await Task.Run(() => File.ReadAllBytes(path)), 2400); } catch (Exception ex) { await Msg("Picture", Plain.Why(ex)); }
                if (!ReferenceEquals(cur, row)) return;   // the person stepped on while it loaded
                if (bi == null) { stage.Children.Add(new TextBlock { Text = "This picture could not be shown.", Foreground = soft, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }); return; }
                stage.Children.Add(ZoomHost(bi, "Picture " + row.Name, false));
                return;
            }
            var big = await ChatBigPreview(path) ?? row.Preview;
            if (!ReferenceEquals(cur, row)) return;
            if (big == null) { stage.Children.Add(new TextBlock { Text = "No preview for this file. Use Open.", Foreground = soft, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }); return; }
            stage.Children.Add(ZoomHost(big, "Preview of " + row.Name, true));
        }

        var overlay = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFA, 0x0B, 0x0C, 0x0C)), RequestedTheme = ElementTheme.Dark, Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) } };
        overlay.Children.Add(stage); overlay.Children.Add(bar); overlay.Children.Add(prev); overlay.Children.Add(next);
        overlay.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Left) { e.Handled = true; await Step(-1); }
            else if (e.Key == Windows.System.VirtualKey.Right) { e.Handled = true; await Step(1); }
        };
        Canvas.SetZIndex(overlay, 100);
        chatViewer = overlay;
        RootGrid.Children.Add(overlay);
        overlay.Opacity = 1;
        close.Focus(FocusState.Programmatic);
        await Load(first);
    }

    /// a small action inside a bubble (not a wide button)
    Button ChatFileChip(string text, bool mine, Func<Task> act)
    {
        var b = new Button
        {
            Content = text, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 12, 5), MinHeight = 0,
            Background = mine ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0, 0, 0)) : ChatPChip, Foreground = ChatPAccent, BorderThickness = new Thickness(0)
        };
        b.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("File", Plain.Why(ex)); } };
        return b;
    }

    Border ChatFileBubble(ChatFileRow r, string peer)
    {
        UpdateChatTheme();
        bool mine = !r.Incoming;
        var waitingToOpen = r.OneView && r.Incoming && r.State == "received" && ChatOneViewFiles.Exists(peer, r.Id);
        var moving = r.State is "receiving" or "sending";
        var thumb = !r.OneView && ChatIsImage(r.Name) ? r.Thumb : null;   // a one-view picture never gets a thumbnail
        var words = r.State switch
        {
            "offered" => "not downloaded yet",
            "waiting" => "waiting for the other device",
            "sending" => "sending " + (r.Size > 0 ? (int)(100.0 * r.Done / r.Size) : 0) + "%",
            "receiving" => "receiving " + (r.Size > 0 ? (int)(100.0 * r.Done / r.Size) : 0) + "%",
            "sent" => "",   // the ticks say it: the other device has the whole file
            "received" => r.OneView ? (waitingToOpen ? "sealed, waiting to be opened" : "opened or expired: erased") : "",
            "cancelled" => "cancelled",
            "failed" => "not completed",
            _ => r.State
        };
        var stack = new StackPanel { Spacing = 6 };
        if (thumb != null)
        {
            double w = 260, h = Math.Clamp(w * r.ThumbRatio, 110, 340);
            var frame = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(12), Background = new ImageBrush { ImageSource = thumb, Stretch = Stretch.UniformToFill } };
            var open = new Button { Content = frame, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(open, "Picture " + r.Name + ". Press to open it large.");
            ToolTipService.SetToolTip(open, r.Name);
            open.Click += async (_, _) => { try { await ShowChatPicture(r); } catch (Exception ex) { await Msg("Picture", Plain.Why(ex)); } };
            stack.Children.Add(open);
        }
        else
        {
            var type = System.IO.Path.GetExtension(r.Name).TrimStart('.').ToUpperInvariant();
            if (r.Preview != null && !r.OneView)   // a PDF, video or Office file: the first page or frame, press to open it
            {
                var pframe = new Border { Width = 260, Height = 150, CornerRadius = new CornerRadius(10), Background = new ImageBrush { ImageSource = r.Preview, Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top } };
                var pbtn = new Button { Content = pframe, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetName(pbtn, "Preview of " + r.Name + ". Press to open the file.");
                pbtn.Click += async (_, _) => { try { await ChatOpenAny(r); } catch (Exception ex) { await Msg("File", Plain.Why(ex)); } };
                if (ChatIsVideo(r.Name))   // a round play mark on the first frame of a video
                {
                    pbtn.Content = null; var pg = new Grid(); pg.Children.Add(pframe);
                    var play = new Grid { Width = 46, Height = 46, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                    play.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 46, Height = 46, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0, 0, 0)) });
                    play.Children.Add(new FontIcon { Glyph = "\uE768", FontSize = 18, Foreground = ChatPWhite, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                    pg.Children.Add(play); pbtn.Content = pg;
                }
                stack.Children.Add(pbtn);
            }
            var head = new Grid { ColumnSpacing = 12 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var glyph = r.OneView ? "\uE7B3" : ChatIsImage(r.Name) ? "\uE91B" : "\uE8A5";
            var badge = r.OneView || ChatIsImage(r.Name) ? ((string Label, string Color)?)null : ChatBadgeOf(r.Name);
            var tile = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top,
                Background = badge is { } bd ? ChatRgb(bd.Color) : ChatPChip,
                Child = badge is { } bl
                    ? new TextBlock { Text = bl.Label, FontSize = bl.Label.Length > 3 ? 10 : 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = ChatPWhite, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    : new FontIcon { Glyph = glyph, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            var tx = new StackPanel { Spacing = 2 };
            tx.Children.Add(new TextBlock { Text = r.OneView ? "One-view picture" : r.Name, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
            tx.Children.Add(new TextBlock { Text = (r.Pages > 0 ? r.Pages + (r.Pages == 1 ? " page · " : " pages · ") : "") + (r.OneView || type.Length == 0 ? "" : type + " · ") + ChatFileSize(r.Size), FontSize = 12, Opacity = 0.75 });
            Grid.SetColumn(tile, 0); Grid.SetColumn(tx, 1);
            head.Children.Add(tile); head.Children.Add(tx);
            stack.Children.Add(head);
        }
        r.Bar = moving ? new ProgressBar { Maximum = 100, Value = r.Size > 0 ? 100.0 * r.Done / r.Size : 0, MinWidth = 220 } : null;
        if (r.Bar != null) stack.Children.Add(r.Bar);
        stack.Children.Add(ChatMetaRow(ChatTime(r.Ts) + (words.Length > 0 ? "  •  " + words : ""), mine && r.State == "sent" ? "delivered" : null));   // "sent" for a file arrives when the other device has all of it: two ticks

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (r.Incoming && r.State is "offered" or "receiving" or "failed")
            chips.Children.Add(ChatFileChip(r.State == "offered" ? "Download" : "Resume", mine, async () => { if (await ChatEngine.AcceptFile(peer, r.Id) is { } err) await Msg("File not received", err); }));
        if (r.State is "waiting" or "receiving" or "sending")
            chips.Children.Add(ChatFileChip("Cancel", mine, () => ChatEngine.CancelFile(peer, r.Id)));
        if (!r.Incoming && r.State is "cancelled" or "failed" && r.Path is { } path)
            chips.Children.Add(ChatFileChip("Retry", mine, async () =>
            {
                if (await ChatEngine.OfferFile(peer, path) is { } err) { await Msg("File not sent", err); return; }   // the old row stays
                await ChatEngine.CancelFile(peer, r.Id); chatFileRows.Remove(peer + "/" + r.Id); DrawChatFiles(peer);
            }));
        if (waitingToOpen)
        {
            chips.Children.Add(ChatFileChip("Open (once)", mine, async () => { await OpenOneViewImage(peer, r.Id); DrawChatFiles(peer); }));
            chips.Children.Add(ChatFileChip("Erase without opening", mine, async () =>
            {
                if (!await Confirm("Erase this picture?", "It is erased from this laptop without being opened. The sender's copy is not affected.", "Erase", "Cancel")) return;
                ChatOneViewFiles.Delete(peer, r.Id); DrawChatFiles(peer);
            }));
        }
        else if (r.Incoming && r.State == "received" && !r.OneView)
        {
            if (thumb == null) chips.Children.Add(ChatFileChip("Open", mine, () => ChatOpenAny(r)));
            chips.Children.Add(ChatFileChip("Save", mine, () => ChatSaveFile(r)));
            chips.Children.Add(ChatFileChip("Show in folder", mine, () => { if (ChatFilePath(r) is { } f) ChatShowInFolder(f); else ChatShowInFolder(ChatEngine.ReceivedDir); return Task.CompletedTask; }));
        }
        if (chips.Children.Count > 0) stack.Children.Add(chips);

        return new Border
        {
            Padding = thumb != null ? new Thickness(6, 6, 6, 6) : new Thickness(12, 8, 12, 8), CornerRadius = ChatBubbleCorners(mine), MaxWidth = 540,
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = ChatBubbleBrush(mine), RequestedTheme = ChatBubbleTheme(mine),
            Child = stack
        };
    }

    /// a cleared or removed chat: its file bubbles go too (the files already saved stay)
    void ChatForgetFiles(string peer)
    {
        foreach (var k in chatFileRows.Keys.Where(k => k.StartsWith(peer + "/")).ToList()) chatFileRows.Remove(k);
        DrawChatFiles(peer);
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
            if (!r.OneView && ChatIsImage(r.Name) && r.Thumb == null && !r.ThumbTried && ChatFilePath(r) is { } pic) _ = LoadChatThumb(r, pic);
            if (!r.OneView && !ChatIsImage(r.Name) && r.Preview == null && !r.PreviewTried && ChatPreviewable(r.Name) && ChatFilePath(r) is { } doc) _ = LoadChatPreview(r, doc);
            list.Children.Add(ChatFileBubble(r, peer));
        }
    }
}
