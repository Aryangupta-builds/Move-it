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
            var glyph = title == "Local Chat" ? "\uE701" : "\uE71B";
            var row = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            var tile = ATile(glyph, title == "Local Chat" ? "TileBlue" : "TileViolet", 72);   // a colour icon each: blue = Local Chat, violet = Web Chat
            tile.HorizontalAlignment = HorizontalAlignment.Center;
            row.Children.Add(tile);
            row.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            row.Children.Add(new TextBlock { Text = about, FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7 });
            var b = new Button { Content = row, Width = 250, Height = 240, Padding = new Thickness(16), CornerRadius = new CornerRadius(24) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, title);
            b.Click += (_, _) => { ToolTitle.Text = title; open(); };
            menu.Children.Add(b);
            if (title == start) direct = open;
        }
        Card("Local Chat", "Paired devices on your network.", () => host.Content = BuildChatDevicesPanel());
        Card("Web Chat", "Any browser. Temporary and encrypted.", () => host.Content = BuildWebChatPanel());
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
            dlg = new ContentDialog { Title = "Global Chat (internet)", Content = new ScrollViewer { Content = list, MaxHeight = 360 }, CloseButtonText = "Close", XamlRoot = Content.XamlRoot };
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
        bool chatMode = false, showLink = false, compact = false;
        string? error = null; string qrFor = "";
        int shownVersion = -1;

        // ----- first screen: link and QR -----
        var startBtn = new Button { Style = ChatRes("MiPrimaryButton"), MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };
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
        var backToChat = new Button { Content = "Back to chat", Style = ChatRes("MiPrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };

        var setup = new StackPanel { Spacing = 14, MaxWidth = 640, Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center };
        setup.Children.Add(new TextBlock { Text = "Start Web Chat, then open the link or scan the QR code in a browser on another device on the same Wi-Fi. This screen turns into the chat as soon as that device opens it.", Style = ChatRes("MiBody") });
        setup.Children.Add(startBtn);
        setup.Children.Add(errText);
        setup.Children.Add(linkRow);
        setup.Children.Add(qrBox);
        setup.Children.Add(status);
        setup.Children.Add(backToChat);
        setup.Children.Add(new TextBlock { Text = "Opening the link on this laptop does not switch to the chat. Messages disappear after 5 minutes, nothing is saved. Messages are encrypted with a key inside the link; use a network you trust. Only devices on your own network can open the link.", Style = ChatRes("MiCaption") });

        // ----- chat screen -----
        var chatSub = new TextBlock { Style = ChatRes("MiCaption") };
        var showLinkBtn = new Button { Content = "Show link / QR", Style = ChatRes("MiButton") };
        var stopBtn = new Button { Content = "Stop Web Chat", Style = ChatRes("MiButton") };
        if (ChatBrush("ErrBrush") is { } stopBrush) stopBtn.Foreground = stopBrush;
        var headText = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        headText.Children.Add(new TextBlock { Text = "Web Chat", Style = ChatRes("MiSubhead") });
        headText.Children.Add(chatSub);
        var headButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var globalBtn = new Button { Content = "Go global", Style = ChatRes("MiButton") };
        globalBtn.Click += async (_, _) =>
        {
            if (!WebChat.GlobalWanted) { if (!WebChat.StartGlobal()) await Msg("Global is not available", "The internet helper (cloudflared) could not start."); return; }
            var ask = new ContentDialog { Title = "Close this chat?", Content = "All messages and files are erased.", PrimaryButtonText = "Close and erase", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot };
            if (await ask.ShowAsync() == ContentDialogResult.Primary) WebChat.Stop();
        };
        headButtons.Children.Add(globalBtn); headButtons.Children.Add(showLinkBtn); headButtons.Children.Add(stopBtn);
        var headGrid = new Grid { ColumnSpacing = 12 };
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(headButtons, 1);
        headGrid.Children.Add(headText); headGrid.Children.Add(headButtons);
        var head = new Border { Padding = new Thickness(16, 10, 16, 10), BorderThickness = new Thickness(0, 0, 0, 1), Child = headGrid };

        var list = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled };

        var input = new TextBox { PlaceholderText = "Type a message", MaxLength = 2000, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(input, "Message");
        var sendBtn = new Button { Content = "Send", Style = ChatRes("MiPrimaryButton"), MinWidth = 80 };
        var composer = new Grid { ColumnSpacing = 8 };
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(sendBtn, 1);
        composer.Children.Add(input); composer.Children.Add(sendBtn);
        var attach = new Button { Content = "Attach", Style = ChatRes("MiButton") };
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(attach, 2); composer.Children.Add(attach);
        attach.Click += async (_, _) =>
        {
            try
            {
                var pick = new Windows.Storage.Pickers.FileOpenPicker();
                pick.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(pick, WinRT.Interop.WindowNative.GetWindowHandle(this));
                if (await pick.PickSingleFileAsync() is not { } file) return;
                if (new FileInfo(file.Path).Length > WebChat.MaxFile || !WebChat.PostFile(file.Name, await File.ReadAllBytesAsync(file.Path))) attach.Content = "Up to 10 MB";
                else attach.Content = "Attach";
            }
            catch { attach.Content = "Could not attach"; }
        };
        var foot = new Border { Padding = new Thickness(16, 10, 16, 10), BorderThickness = new Thickness(0, 1, 0, 0), Child = composer };

        var chat = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        chat.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chat.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        chat.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(scroll, 1); Grid.SetRow(foot, 2);
        chat.Children.Add(head); chat.Children.Add(scroll); chat.Children.Add(foot);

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
            if (qrFor == url) qrImg.Source = img;
        }

        // one refresh for everything: decides the screen, updates what changed (never rebuilds the screen the person is typing in)
        void Sync(bool force)
        {
            try
            {
                bool run = WebChat.Running;
                int dev = run ? WebChat.RemoteDevices : 0;
                if (!run) { chatMode = false; showLink = false; }
                else if (dev > 0) chatMode = true;   // latched: once a device has connected the chat stays until Stop
                FrameworkElement want = run && chatMode && !showLink ? chat : setup;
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
                if (ReferenceEquals(want, chat))
                {
                    if (chatSub.Text != devText) chatSub.Text = devText;
                    int v = WebChat.Version;
                    if (force || v != shownVersion) { shownVersion = v; DrawMessages(); }
                    return;
                }

                startBtn.Content = run ? "Stop Web Chat" : "Start Web Chat";
                startBtn.Style = ChatRes(run ? "MiButton" : "MiPrimaryButton");
                errText.Text = error ?? ""; errText.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
                linkRow.Visibility = qrBox.Visibility = run ? Visibility.Visible : Visibility.Collapsed;
                backToChat.Visibility = run && chatMode ? Visibility.Visible : Visibility.Collapsed;
                status.Visibility = run ? Visibility.Visible : Visibility.Collapsed;
                status.Text = run ? (dev == 0 ? "Waiting for another device to open the link..." : devText + ".") : "";
                var url = !run ? "" : WebChat.GlobalUrl is { Length: > 0 } pub ? pub : WebChat.Url;
                if (link.Text != url) link.Text = url;
                if (qrFor != url) { qrFor = url; qrImg.Source = null; if (url.Length > 0) _ = LoadQr(url); }
            }
            catch { }
        }

        void StartStop()
        {
            error = null;
            if (WebChat.Running) WebChat.Stop();
            else { try { WebChat.Start(); } catch (Exception ex) { error = "Could not start: " + ex.Message; } }
            chatMode = false; showLink = false; shownVersion = -1;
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
        stopBtn.Click += (_, _) => StartStop();
        showLinkBtn.Click += (_, _) => { showLink = true; Sync(true); };
        backToChat.Click += (_, _) => { showLink = false; Sync(true); };
        sendBtn.Click += (_, _) => SendMessage();
        input.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; SendMessage(); } };
        copy.Click += async (_, _) =>
        {
            try { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(WebChat.Url); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); }
            catch { error = "Could not copy. Select the link and press Ctrl+C."; Sync(true); return; }
            copy.Content = "Copied"; await Task.Delay(1500); copy.Content = "Copy";
        };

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
            chatMode = false; showLink = false;
            Compact(false);
        };

        Sync(true);
        return root;
    }
}
