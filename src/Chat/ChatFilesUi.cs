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
            var r = await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = title, Content = combo, PrimaryButtonText = "OK", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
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
    /// closes the full-window picture viewer (Esc, the X button and the mouse Back button also come here)
    void CloseChatViewer() { if (chatViewer == null) return; RootGrid.Children.Remove(chatViewer); chatViewer = null; }

    /// a picture over the whole window (Phase 4c): mouse wheel = zoom, drag = move a zoomed picture, double click = zoom in / out, Esc or X = close. Save only for a received picture; Open uses the Photos app or another viewer.
    async Task ShowChatPicture(ChatFileRow r)
    {
        var path = ChatFilePath(r);
        if (path == null) { await Msg("Picture", "The picture is not on this laptop any more."); return; }
        if (chatViewer != null) return;
        BitmapImage? bi;
        try { bi = await ChatBitmapFrom(await Task.Run(() => File.ReadAllBytes(path)), 2400); }
        catch (Exception ex) { await Msg("Picture", ex.Message); return; }
        if (bi == null) { await Msg("Picture", "This picture could not be shown."); return; }
        if (chatViewer != null) return;

        var img = new Image { Source = bi, Stretch = Stretch.Uniform, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5) };
        var tf = new CompositeTransform(); img.RenderTransform = tf;
        AutomationProperties.SetName(img, "Picture " + r.Name);
        var host = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Padding = new Thickness(0, 56, 0, 8) };
        host.Children.Add(img);
        host.SizeChanged += (_, e) => host.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        void Limit()   // the picture cannot be dragged out of the window
        {
            var mx = host.ActualWidth * (tf.ScaleX - 1) / 2; var my = host.ActualHeight * (tf.ScaleY - 1) / 2;
            tf.TranslateX = Math.Clamp(tf.TranslateX, -mx, mx); tf.TranslateY = Math.Clamp(tf.TranslateY, -my, my);
        }
        void Zoom(double to) { to = Math.Clamp(to, 1, 8); tf.ScaleX = tf.ScaleY = to; Limit(); }
        host.PointerWheelChanged += (_, e) => { var d = e.GetCurrentPoint(host).Properties.MouseWheelDelta; Zoom(tf.ScaleX * (d > 0 ? 1.15 : 1 / 1.15)); e.Handled = true; };
        host.DoubleTapped += (_, e) => { if (tf.ScaleX > 1) { tf.TranslateX = tf.TranslateY = 0; Zoom(1); } else Zoom(2.5); e.Handled = true; };
        Windows.Foundation.Point? last = null;
        host.PointerPressed += (_, e) => { if (tf.ScaleX > 1) { last = e.GetCurrentPoint(host).Position; host.CapturePointer(e.Pointer); } };
        host.PointerMoved += (_, e) => { if (last is { } l) { var q = e.GetCurrentPoint(host).Position; tf.TranslateX += q.X - l.X; tf.TranslateY += q.Y - l.Y; last = q; Limit(); } };
        host.PointerReleased += (_, e) => { last = null; host.ReleasePointerCaptures(); };
        host.PointerCanceled += (_, _) => last = null;

        Button Round(string glyph, string name, Func<Task> act)
        {
            var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Width = 40, Height = 40, Padding = new Thickness(0), CornerRadius = new CornerRadius(20), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 255, 255, 255)), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(b, name); ToolTipService.SetToolTip(b, name);
            b.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("File", ex.Message); } };
            return b;
        }
        var close = Round("\uE711", "Close (Esc)", () => { CloseChatViewer(); return Task.CompletedTask; });
        var bar = new Grid { Height = 48, Padding = new Thickness(12, 0, 150, 0), ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = r.Name, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
        Grid.SetColumn(title, 1); bar.Children.Add(close); bar.Children.Add(title);
        if (r.Incoming) { var save = Round("\uE896", "Save", () => ChatSaveFile(r)); Grid.SetColumn(save, 2); bar.Children.Add(save); }
        var open = Round("\uE8A7", "Open in another app", () => ChatOpenFile(r)); Grid.SetColumn(open, 3); bar.Children.Add(open);

        var overlay = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFA, 0, 0, 0)), RequestedTheme = ElementTheme.Dark };
        overlay.Children.Add(host); overlay.Children.Add(bar);
        Canvas.SetZIndex(overlay, 100);
        chatViewer = overlay;
        RootGrid.Children.Add(overlay);
        close.Focus(FocusState.Programmatic);
    }

    /// a small action inside a bubble (not a wide button)
    Button ChatFileChip(string text, bool mine, Func<Task> act)
    {
        var b = new Button
        {
            Content = text, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 12, 5), MinHeight = 0,
            Background = mine ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 255, 255, 255)) : ChatPChip, Foreground = mine ? ChatPWhite : ChatPAccent, BorderThickness = new Thickness(0)
        };
        b.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("File", ex.Message); } };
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
            open.Click += async (_, _) => { try { await ShowChatPicture(r); } catch (Exception ex) { await Msg("Picture", ex.Message); } };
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
                pbtn.Click += async (_, _) => { try { await ChatOpenFile(r); } catch (Exception ex) { await Msg("File", ex.Message); } };
                stack.Children.Add(pbtn);
            }
            var head = new Grid { ColumnSpacing = 12 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var glyph = r.OneView ? "\uE7B3" : ChatIsImage(r.Name) ? "\uE91B" : "\uE8A5";
            var tile = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top,
                Background = mine ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 255, 255, 255)) : ChatPChip,
                Child = new FontIcon { Glyph = glyph, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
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
            if (thumb == null) chips.Children.Add(ChatFileChip("Open", mine, () => ChatIsImage(r.Name) ? ShowChatPicture(r) : ChatOpenFile(r)));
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
