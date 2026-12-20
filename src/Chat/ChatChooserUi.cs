using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Chat: the same two choices as the Android app (Local Chat, Web Chat). Global Chat is not a card any more: it is the "Global Chat (internet)" button inside Local Chat (AddChatGlobal).
public sealed partial class MainWindow
{
    FrameworkElement BuildChatChooser(string? start = null)
    {
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var menu = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 20, Margin = new Thickness(24) };   // centred in the page, both ways
        Action? direct = null;
        void Card(string title, string about, Action open)
        {
            var glyph = title == "Local Chat" ? "\uE8BD" : "\uE71B";
            var row = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            var tile = ATile(glyph, title == "Local Chat" ? "TileBlue" : "TileViolet", 72);   // a colour icon each: blue = Local Chat, violet = Web Chat
            tile.HorizontalAlignment = HorizontalAlignment.Center;
            row.Children.Add(tile);
            row.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            row.Children.Add(new TextBlock { Text = about, FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7, MinHeight = 36 });   // same height on both cards, so icons and titles line up
            var b = new Button { Content = row, Width = 250, Height = 240, Padding = new Thickness(16), CornerRadius = new CornerRadius(24) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, title);
            b.Click += (_, _) => { ToolTitle.Text = title; open(); };
            menu.Children.Add(b);
            if (title == start) direct = open;
        }
        Card("Local Chat", "Paired devices on your network.", () => host.Content = BuildChatDevicesPanel());
        Card("Web Chat", "Any browser. Temporary and encrypted.", () => host.Content = BuildWebChatPanel());
        FillToolHeight(menu);
        host.Content = menu;
        direct?.Invoke();   // the command palette opens one kind of chat straight away
        return host;
    }

    /// "Global Chat (internet)": paired devices over the internet, only while the person allows it. It used to be a card in the chooser; now it lives inside Local Chat, like on Android.
    void AddChatGlobal(Panel root)
    {
        var b = new Button { Content = "Global Chat (internet)", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(b, "Global Chat over the internet");
        b.Click += async (_, _) =>
        {
            ChatDevice? pick = null;
            ContentDialog? dlg = null;
            var list = new StackPanel { Spacing = 8 };
            list.Children.Add(new TextBlock { Text = "Chat with a paired device over the internet, only while you allow it.", TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
            var paired = ChatDevices.All().Where(d => d.Approved).ToList();
            if (paired.Count == 0) list.Children.Add(new TextBlock { Text = "No paired devices yet. Pair one first.", TextWrapping = TextWrapping.Wrap });
            foreach (var d in paired)
            {
                var x = new Button { Content = ChatProfiles.NameOf(d) + ": remote access", HorizontalAlignment = HorizontalAlignment.Stretch };
                x.Click += (_, _) => { pick = d; dlg?.Hide(); };
                list.Children.Add(x);
            }
            dlg = new ContentDialog { Title = "Global Chat (internet)", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = list, MaxHeight = 360 }, CloseButtonText = "Close", XamlRoot = Content.XamlRoot };
            try { await dlg.ShowAsync(); } catch { }
            if (pick != null) await ChatRemoteDialog(pick);
        };
        root.Children.Add(b);
    }

    // ---------- Web Chat ----------
    // Before anyone connects: Start/Stop, the link with Copy, and a QR code.
    // As soon as ANOTHER device opens the link (this laptop's own browser does not count) the panel turns into a full chat view: the laptop reads and answers here.
    // The chat stays until Stop Web Chat. "Show link / QR" shows the first screen again; Back (top left) stops Web Chat and leaves.
    FrameworkElement BuildWebChatPanel()
    {
        UpdateChatTheme();
        var dark = chatDarkFlag;
        var root = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        FrameworkElement? shown = null;
        bool chatMode = false, compact = false;
        string? error = null; string qrFor = "";
        int shownVersion = -1;

        // ----- first screen: link and QR -----
        var startBtn = new Button { Style = ChatRes("MiPrimaryButton"), MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };   // only used as "Stop Web Chat" while it runs
        // Start Web Chat: two big choices, on this Wi-Fi only (Local network) or reachable over the internet (Global)
        Button StartChoice(string title, string about, bool primary)
        {
            var c = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
            c.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center });
            c.Children.Add(new TextBlock { Text = about, FontSize = 12, Opacity = 0.75, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var b = new Button { Content = c, Style = ChatRes(primary ? "MiPrimaryButton" : "MiButton"), Width = 210, MinHeight = 72, Padding = new Thickness(12, 8, 12, 8) };
            AutomationProperties.SetName(b, "Start Web Chat: " + title);
            return b;
        }
        var localStartBtn = StartChoice("Local network", "Same Wi-Fi only", true);
        var globalStartBtn = StartChoice("Global (internet)", "Any network, needs internet", false);
        var startRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        startRow.Children.Add(localStartBtn); startRow.Children.Add(globalStartBtn);
        bool globalChosen = false;
        var errText = new TextBlock { Style = ChatRes("MiBody"), Visibility = Visibility.Collapsed };
        if (ChatBrush("ErrBrush") is { } errBrush) errText.Foreground = errBrush;
        var link = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(link, "Web Chat link");
        var copy = new Button { Content = "Copy", Style = ChatRes("MiButton"), VerticalAlignment = VerticalAlignment.Top };
        var linkRow = new Grid { ColumnSpacing = 8, Visibility = Visibility.Collapsed };
        linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(copy, 1);
        linkRow.Children.Add(link); linkRow.Children.Add(copy);
        var qrImg = new Image { Width = 200, Height = 200 };
        AutomationProperties.SetName(qrImg, "QR code for the Web Chat link");
        var qrBox = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(12), Padding = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left, Child = qrImg, Visibility = Visibility.Collapsed };
        var status = new TextBlock { Style = ChatRes("MiBody"), Visibility = Visibility.Collapsed };

        var setup = new StackPanel { Spacing = 14, MaxWidth = 640, Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center };
        setup.Children.Add(new TextBlock { Text = "Start Web Chat, then open the link or scan the QR code in a browser on another device on the same Wi-Fi. This screen turns into the chat as soon as that device opens it.", Style = ChatRes("MiBody") });
        setup.Children.Add(startRow);
        setup.Children.Add(startBtn);
        setup.Children.Add(errText);
        setup.Children.Add(linkRow);
        setup.Children.Add(qrBox);
        setup.Children.Add(status);
        setup.Children.Add(new TextBlock { Text = "Opening the link on this laptop does not switch to the chat. Messages disappear after 5 minutes, nothing is saved. Messages are encrypted with a key inside the link; use a network you trust. Only devices on your own network can open the link.", Style = ChatRes("MiCaption") });

        setup.VerticalAlignment = VerticalAlignment.Center;
        setup.MaxWidth = 560; setup.Padding = new Thickness(32); setup.CornerRadius = new CornerRadius(24);
        // the card must follow the real theme (a direct lookup of the theme brush gave white, with white text on it: an empty-looking card)
        setup.Background = ChatRgb(!dark ? "#FFFFFF" : System.IO.File.Exists(OledFlag) ? "#000000" : "#1C1E23");
        if (dark && System.IO.File.Exists(OledFlag)) { setup.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White); setup.BorderThickness = new Thickness(2); }
        else { setup.BorderBrush = ChatRgb(dark ? "#2A2D34" : "#E4E8EF"); setup.BorderThickness = new Thickness(1); }
        setup.Children.Insert(0, new TextBlock { Text = "Web Chat", Style = ChatRes("MiSubhead") });
        setup.Children.Insert(1, new TextBlock { Text = "No app or account needed on the other device. Messages disappear after 5 minutes and nothing is saved.", Style = ChatRes("MiBody"), TextWrapping = TextWrapping.Wrap });
        setup.Children.Insert(setup.Children.IndexOf(startRow),  new TextBlock { Text = "Starting Web Chat turns on a small server on this laptop. It stays on while Move It is open, until you stop it.", Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        foreach (var child in setup.Children)
        {
            if (child is TextBlock text) { text.TextAlignment = TextAlignment.Center; text.HorizontalAlignment = HorizontalAlignment.Center; }
        }
        startBtn.HorizontalAlignment = HorizontalAlignment.Center;
        qrBox.HorizontalAlignment = HorizontalAlignment.Center; qrBox.Margin = new Thickness(0, 6, 0, 6);
        link.HorizontalAlignment = HorizontalAlignment.Stretch;

        // wide card: the QR code sits NEXT TO the link and the buttons, so the whole start screen fits the window (16:9) with no scrolling
        setup.Children.Remove(qrBox);
        var textCol = new StackPanel { Spacing = 10, MaxWidth = 440, VerticalAlignment = VerticalAlignment.Center };
        foreach (var kidEl in setup.Children.ToList()) { setup.Children.Remove(kidEl); textCol.Children.Add(kidEl); }
        var cardGrid = new Grid { ColumnSpacing = 28, HorizontalAlignment = HorizontalAlignment.Center };
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        qrBox.Margin = new Thickness(0); qrBox.VerticalAlignment = VerticalAlignment.Center; qrImg.Width = 220; qrImg.Height = 220;
        Grid.SetColumn(qrBox, 1); cardGrid.Children.Add(textCol); cardGrid.Children.Add(qrBox);
        setup.Children.Add(cardGrid);
        setup.MaxWidth = 860; setup.Padding = new Thickness(26); setup.Spacing = 0; setup.Margin = new Thickness(16);

        // ----- chat screen -----
        var chatSub = new TextBlock { Style = ChatRes("MiCaption") };
        // "Link / QR" opens a dropdown under the button: QR on top, the live link and Copy below
        var fQr = new Image { Width = 220, Height = 220 };
        AutomationProperties.SetName(fQr, "QR code for the Web Chat link");
        var fLink = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Width = 260 };
        AutomationProperties.SetName(fLink, "Web Chat link");
        var fCopy = new Button { Content = "Copy link", Style = ChatRes("MiPrimaryButton"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var fly = new StackPanel { Spacing = 10 };
        fly.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(14), Padding = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Center, Child = fQr });
        fly.Children.Add(fLink); fly.Children.Add(fCopy);
        var showLinkBtn = new Button { Content = "Link / QR", Style = ChatRes("MiButton"), Flyout = new Flyout { Content = fly, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight } };
        var stopBtn = new Button { Content = "Stop", Style = ChatRes("MiButton") };
        if (ChatBrush("ErrBrush") is { } stopBrush) stopBtn.Foreground = stopBrush;
        var headText = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        headText.Children.Add(new TextBlock { Text = "Web Chat", Style = ChatRes("MiSubhead") });
        headText.Children.Add(chatSub);
        var e2e = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        e2e.Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.Colors.MediumSeaGreen), VerticalAlignment = VerticalAlignment.Center });
        e2e.Children.Add(new TextBlock { Text = "End-to-end encrypted", Style = ChatRes("MiCaption"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.MediumSeaGreen) });
        headText.Children.Add(e2e);
        var headButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var globalBtn = new Button { Content = "Go global", Style = ChatRes("MiButton") };
        globalBtn.Click += async (_, _) =>
        {
            if (!WebChat.GlobalWanted) { if (!WebChat.StartGlobal()) await Msg("Global is not available", "The internet helper (cloudflared) could not start."); return; }
            var ask = new ContentDialog { Title = "Close this chat?", Content = "All messages and files are erased.", PrimaryButtonText = "Close and erase", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CloseButtonStyle = ChatRes("MiButton"), CornerRadius = new CornerRadius(14), XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme };
            if (await ask.ShowAsync() == ContentDialogResult.Primary) WebChat.Stop();
        };
        headButtons.Children.Add(globalBtn); headButtons.Children.Add(showLinkBtn); headButtons.Children.Add(stopBtn);
        var headGrid = new Grid { ColumnSpacing = 12 };
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headGrid.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
        var logo = new Image { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center, Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png"))) };
        Grid.SetColumn(headText, 1); Grid.SetColumn(headButtons, 2);
        headGrid.Children.Add(logo); headGrid.Children.Add(headText); headGrid.Children.Add(headButtons);
        var head = new Border { Padding = new Thickness(16, 10, 16, 10), BorderThickness = new Thickness(0, 0, 0, 1), Child = headGrid };
        // a browser user asked to go global: Allow / Deny, then a ring until the address is ready
        var askRing = new ProgressRing { Width = 18, Height = 18 };
        var askText = new TextBlock { Style = ChatRes("MiBody"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
        var allow = new Button { Content = "Allow", Style = ChatRes("MiPrimaryButton") };
        var deny = new Button { Content = "Deny", Style = ChatRes("MiButton") };
        var askBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        askBar.Children.Add(askRing); askBar.Children.Add(askText); askBar.Children.Add(allow); askBar.Children.Add(deny);
        var headStack = new StackPanel(); head.Child = null; headStack.Children.Add(headGrid); headStack.Children.Add(askBar); head.Child = headStack;
        allow.Click += (_, _) => WebChat.Answer(true);
        deny.Click += (_, _) => WebChat.Answer(false);

        var list = new StackPanel { Spacing = 8, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };   // new messages sit just above the text box
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled };
        scroll.SizeChanged += (_, e) => list.Width = Math.Max(120, e.NewSize.Width - 32 - 14);   // sent bubbles hug the right edge, received the left, nothing leaves the window

        var input = new TextBox { PlaceholderText = "Type a message", MaxLength = 2000, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(input, "Message");
        input.CornerRadius = new CornerRadius(22); input.MinHeight = 44; input.Padding = new Thickness(18, 11, 18, 8);
        Button Round(string glyph, string name, string style)
        {
            var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 18 }, Style = ChatRes(style), Width = 44, Height = 44, MinWidth = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(22) };
            AutomationProperties.SetName(b, name); ToolTipService.SetToolTip(b, name);
            return b;
        }
        var attach = Round("\uE723", "Attach a file", "MiButton");
        var sendBtn = Round("\uE724", "Send", "MiPrimaryButton");
        var composer = new Grid { ColumnSpacing = 8, MaxWidth = 852 };
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(input, 1); Grid.SetColumn(sendBtn, 2);
        composer.Children.Add(attach); composer.Children.Add(input); composer.Children.Add(sendBtn);
        async Task SendFile(Windows.Storage.StorageFile file)
        {
            if (new FileInfo(file.Path).Length > WebChat.MaxFile || !WebChat.PostFile(file.Name, await File.ReadAllBytesAsync(file.Path)))
                await Msg("File not sent", file.Name + ": choose a file up to 10 MB.");
        }
        async Task PickAndSend(params string[] types)
        {
            try
            {
                var pick = new Windows.Storage.Pickers.FileOpenPicker();
                foreach (var t in types) pick.FileTypeFilter.Add(t);
                WinRT.Interop.InitializeWithWindow.Initialize(pick, WinRT.Interop.WindowNative.GetWindowHandle(this));
                if (await pick.PickSingleFileAsync() is { } file) await SendFile(file);
            }
            catch (Exception ex) { await Msg("File not sent", ex.Message); }
        }
        // WhatsApp-style attach menu: Document, Photos, Videos, Audio, each with its own Fluent icon
        var attachMenu = new MenuFlyout();
        MenuFlyoutItem AttachItem(string glyph, string text, params string[] types)
        {
            var it = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, MinHeight = 44, Padding = new Thickness(14, 8, 24, 8) };
            it.Click += async (_, _) => await PickAndSend(types);
            return it;
        }
        attachMenu.Items.Add(AttachItem("\uE8A5", "Document", "*"));
        attachMenu.Items.Add(AttachItem("\uEB9F", "Photos", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic"));
        attachMenu.Items.Add(AttachItem("\uE714", "Videos", ".mp4", ".mkv", ".mov", ".avi", ".webm", ".3gp"));
        attachMenu.Items.Add(AttachItem("\uE8D6", "Audio", ".mp3", ".m4a", ".wav", ".aac", ".ogg", ".flac", ".opus"));
        attach.Flyout = attachMenu;
        var foot = new Border { Padding = new Thickness(16, 10, 16, 10), BorderThickness = new Thickness(0, 1, 0, 0), Child = composer };

        var chat = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        chat.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chat.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        chat.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(scroll, 1); Grid.SetRow(foot, 2);
        chat.Children.Add(head); chat.Children.Add(scroll); chat.Children.Add(foot);

        // drag files anywhere on the chat to send them
        var dropHint = new Border { BorderThickness = new Thickness(3), BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(150, 0, 0, 0)), CornerRadius = new CornerRadius(12), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Child = new TextBlock { Text = "Drop to send (up to 10 MB each)", FontSize = 20, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        Grid.SetRowSpan(dropHint, 3); chat.Children.Add(dropHint);
        chat.AllowDrop = true;
        chat.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);   // without a background the empty areas get no drag events
        chat.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy; dropHint.Visibility = Visibility.Visible;
        };
        chat.DragLeave += (_, _) => dropHint.Visibility = Visibility.Collapsed;
        chat.Drop += async (_, e) =>
        {
            dropHint.Visibility = Visibility.Collapsed;
            try { foreach (var item in await e.DataView.GetStorageItemsAsync()) if (item is Windows.Storage.StorageFile f) await SendFile(f); }
            catch (Exception ex) { await Msg("File not sent", ex.Message); }
        };

        void Brushes()
        {
            head.Background = ChatPBar; head.BorderBrush = ChatPLine;
            foot.Background = ChatPBar; foot.BorderBrush = ChatPLine;
            scroll.Background = ChatPPane;
        }
        Brushes();

        // the chat fills the page area exactly: the messages scroll inside, the page itself does not
        void Fit()
        {
            try
            {
                if (!ReferenceEquals(shown, chat)) { root.Height = double.NaN; return; }
                double h = ToolScroll.ActualHeight > 200 ? ToolScroll.ActualHeight - 14 : RootGrid.ActualHeight - 120;
                root.Height = Math.Max(360, h);
            }
            catch { }
        }
        void Compact(bool on) { if (compact == on) return; compact = on; ChatCompact(on); }   // no big title and no 1000 px limit while chatting

        Border Bubble(WebChat.Msg m)
        {
            var sp = new StackPanel { Spacing = 2 };
            sp.Children.Add(new TextBlock { Text = (m.FromApp ? "You" : m.From) + "  •  " + m.At.ToLocalTime().ToString("t"), Style = ChatRes("MiCaption") });
            if (m.Text.Length > 34 && m.Text[0] == WebChat.FileMark)
            {
                string id = m.Text.Substring(1, 32), name = m.Text[34..];
                var save = new Button { Content = "Save " + name, Style = ChatRes("MiButton") };
                save.Click += async (_, _) =>
                {
                    try
                    {
                        if (WebChat.FileData(id) is not { } data) { save.Content = "File has disappeared"; return; }
                        var pick = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(name) };
                        var ext = Path.GetExtension(name);
                        pick.FileTypeChoices.Add("File", new List<string> { ext.Length > 1 ? ext : ".bin" });
                        WinRT.Interop.InitializeWithWindow.Initialize(pick, WinRT.Interop.WindowNative.GetWindowHandle(this));
                        if (await pick.PickSaveFileAsync() is { } file) await File.WriteAllBytesAsync(file.Path, data);
                    }
                    catch { save.Content = "Could not save"; }
                };
                sp.Children.Add(save);
            }
            else sp.Children.Add(new TextBlock { Text = m.Text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            return new Border
            {
                Padding = new Thickness(12, 8, 12, 8), CornerRadius = ChatBubbleCorners(m.FromApp), MaxWidth = 540,
                HorizontalAlignment = m.FromApp ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Background = ChatBubbleBrush(m.FromApp), RequestedTheme = ChatBubbleTheme(m.FromApp),
                Child = sp
            };
        }

        void DrawMessages()
        {
            var msgs = WebChat.Snapshot();
            bool near = scroll.ScrollableHeight - scroll.VerticalOffset < 80;   // stay at the bottom only when the reader is already there
            list.Children.Clear();
            if (msgs.Count == 0)
                list.Children.Add(new TextBlock { Text = "No messages yet. Write below, or wait for the other device.", Style = ChatRes("MiBody"), Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0) });
            else foreach (var m in msgs) list.Children.Add(Bubble(m));
            if (near) { scroll.UpdateLayout(); scroll.ChangeView(null, scroll.ScrollableHeight, null, true); }
        }

        async Task LoadQr(string url)
        {
            var img = await ChatPairQr(url);
            if (qrFor == url) qrImg.Source = fQr.Source = img;
        }

        // one refresh for everything: decides the screen, updates what changed (never rebuilds the screen the person is typing in)
        void Sync(bool force)
        {
            try
            {
                bool run = WebChat.Running;
                int dev = run ? WebChat.RemoteDevices : 0;
                if (!run) { chatMode = false; }
                else if (dev > 0) chatMode = true;   // latched: once a device has connected the chat stays until Stop
                FrameworkElement want = run && chatMode ? chat : setup;
                if (!ReferenceEquals(shown, want))
                {
                    root.Children.Clear(); root.Children.Add(want); shown = want; force = true;
                    Compact(ReferenceEquals(want, chat));
                    Fit();
                }

                UpdateChatTheme();
                if (dark != chatDarkFlag) { dark = chatDarkFlag; Brushes(); force = true; }

                var devText = dev == 0 ? "No device connected right now" : dev == 1 ? "1 device connected" : dev + " devices connected";
                if (dev > 0) devText += "  (" + WebChat.DeviceNumbers + ")";
                globalBtn.Content = WebChat.GlobalWanted ? "Close chat" : "Go global";
                if (!run) globalChosen = false;
                var url = !run ? "" : WebChat.GlobalUrl is { Length: > 0 } pub ? pub : globalChosen && WebChat.GlobalWanted ? "" : WebChat.Url;   // Global chosen: the link shows when the internet address is ready
                if (link.Text != url) link.Text = fLink.Text = url;
                if (qrFor != url) { qrFor = url; qrImg.Source = fQr.Source = null; if (url.Length > 0) _ = LoadQr(url); }
                if (ReferenceEquals(want, chat))
                {
                    if (chatSub.Text != devText) chatSub.Text = devText;
                    var state = WebChat.GlobalState;
                    askBar.Visibility = state is "asked" or "starting" or "failed" ? Visibility.Visible : Visibility.Collapsed;
                    askRing.IsActive = state == "starting"; askRing.Visibility = state == "starting" ? Visibility.Visible : Visibility.Collapsed;
                    allow.Visibility = deny.Visibility = state == "asked" ? Visibility.Visible : Visibility.Collapsed;
                    askText.Text = state == "asked" ? WebChat.Asker + " wants to make this chat global (reachable over the internet)." : state == "starting" ? "Going global..." : "Could not go global: " + WebChat.GlobalFail + " The local chat keeps running.";
                    int v = WebChat.Version;
                    if (force || v != shownVersion) { shownVersion = v; DrawMessages(); }
                    return;
                }

                startBtn.Content = "Stop Web Chat"; startBtn.Style = ChatRes("MiButton");
                startBtn.Visibility = run ? Visibility.Visible : Visibility.Collapsed;
                startRow.Visibility = run ? Visibility.Collapsed : Visibility.Visible;
                errText.Text = error ?? ""; errText.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
                linkRow.Visibility = qrBox.Visibility = run && url.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                status.Visibility = run ? Visibility.Visible : Visibility.Collapsed;
                status.Text = run ? (url.Length == 0 ? (WebChat.GlobalFail.Length > 0 ? "Could not go global: " + WebChat.GlobalFail : "Preparing the global link...") : dev == 0 ? "Waiting for another device to open the link..." : devText + ".") : "";
            }
            catch { }
        }

        void StartStop(bool global = false)
        {
            error = null;
            if (WebChat.Running) { WebChat.Stop(); globalChosen = false; }
            else
            {
                try
                {
                    WebChat.Start();
                    if (global)
                    {
                        globalChosen = true;
                        if (!WebChat.StartGlobal()) { globalChosen = false; error = "Global is not available: the internet helper (cloudflared) could not start. The local chat is running."; }
                    }
                }
                catch (Exception ex) { error = "Could not start: " + ex.Message; }
            }
            chatMode = false; shownVersion = -1;
            Sync(true);
        }

        void SendMessage()
        {
            var text = input.Text.Trim();
            if (text.Length == 0) return;
            if (!WebChat.PostFromApp(text)) { Sync(true); return; }   // stopped meanwhile: the first screen shows
            input.Text = ""; shownVersion = -1;
            Sync(false);
            input.Focus(FocusState.Programmatic);
        }

        startBtn.Click += (_, _) => StartStop();
        localStartBtn.Click += (_, _) => StartStop(false);
        globalStartBtn.Click += (_, _) => StartStop(true);
        stopBtn.Click += (_, _) => StartStop();
        sendBtn.Click += (_, _) => SendMessage();
        input.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; SendMessage(); } };
        async Task CopyLink(Button b, string label)
        {
            try { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(link.Text); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); }
            catch { b.Content = "Select the link, press Ctrl+C"; return; }
            b.Content = "Copied"; await Task.Delay(1500); b.Content = label;
        }
        copy.Click += async (_, _) => await CopyLink(copy, "Copy");
        fCopy.Click += async (_, _) => await CopyLink(fCopy, "Copy link");

        // a timer notices new messages and devices coming and going (the page is built from code, so it owns its timer)
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) => { if (root.XamlRoot == null) return; Sync(false); };
        SizeChangedEventHandler fit = (_, _) => Fit();
        root.Loaded += (_, _) =>
        {
            try { ToolScroll.SizeChanged -= fit; ToolScroll.SizeChanged += fit; timer.Start(); } catch { }
            Sync(true);
        };
        // Back (or any other way out of this page): stop the timer, stop the server, give the normal tool-page look back
        root.Unloaded += (_, _) =>
        {
            try { timer.Stop(); ToolScroll.SizeChanged -= fit; } catch { }
            try { WebChat.Stop(); } catch { }
            chatMode = false;
            Compact(false);
        };

        Sync(true);
        return root;
    }
}
