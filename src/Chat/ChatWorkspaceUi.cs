using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace MoveIt;

// Local Chat workspace (Phase 11B). On a wide window the chat page is two panes: a list of conversations on the left (every paired device and every group, newest first, with
// a short preview, the time, an unread number and a connected dot) and ONE open conversation on the right. On a narrow window the earlier single page stays as it was.
// Nothing here sends, stores or decrypts anything: the preview is the newest message that is already saved on this laptop, drawn only inside the chat page (which the app lock covers).
// The "read" marks are only the ID of the newest message that was on screen, saved sealed (ChatVault) next to the history. They are not sent to the other device.
// Limit: the unread number is counted on this laptop only. A message that disappeared before it was read is not counted.

/// which message of a conversation was the newest one on screen the last time it was open (a local note, never sent anywhere)
public static class ChatReadMarks
{
    static readonly object gate = new();
    static Dictionary<string, string>? cache;
    static string FilePath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "read.json");

    static Dictionary<string, string> Load()
    {
        if (cache != null) return cache;
        try
        {
            var text = ChatVault.ReadText(FilePath, "read", "marks", out _);
            cache = text == null ? new() : JsonSerializer.Deserialize<Dictionary<string, string>>(text) ?? new();
        }
        catch { cache = new(); }   // an unreadable note only means: everything counts as read again
        return cache;
    }

    static void Save()
    {
        try { ChatVault.WriteText(FilePath, "read", "marks", JsonSerializer.Serialize(cache ?? new())); } catch { }
    }

    /// how many messages from the other side came after the last one that was on screen. A conversation seen for the first time counts what is already there as read.
    public static int Unread(string key, IReadOnlyList<(string Id, bool Mine)> msgs)
    {
        lock (gate)
        {
            var d = Load();
            if (!d.TryGetValue(key, out var last))
            {
                d[key] = msgs.Count > 0 ? msgs[^1].Id : "";   // "" = nothing was there yet: the first message that arrives is unread
                Save();
                return 0;
            }
            var from = 0;
            if (last.Length > 0)
            {
                var i = -1;
                for (var k = msgs.Count - 1; k >= 0; k--) if (msgs[k].Id == last) { i = k; break; }
                if (i < 0) return 0;   // that message is gone (disappeared): we cannot tell, so nothing is called unread
                from = i + 1;
            }
            var n = 0;
            for (var k = from; k < msgs.Count; k++) if (!msgs[k].Mine) n++;
            return n;
        }
    }

    public static void MarkRead(string key, string? newestId)
    {
        if (string.IsNullOrEmpty(newestId)) return;
        lock (gate)
        {
            var d = Load();
            if (d.TryGetValue(key, out var old) && old == newestId) return;
            d[key] = newestId; Save();
        }
    }

    public static void Forget(string key) { lock (gate) { var d = Load(); if (d.Remove(key)) Save(); } }
}

public sealed record ChatListItem(string Key, string Title, string Preview, long Ts, int Unread, bool Online, bool Group, string Platform = "");

public sealed partial class MainWindow
{
    bool chatWide;                         // the window is wide enough for the two panes
    bool chatSideOn;                       // the list is really shown (wide AND at least one device is paired)
    Action? chatSideFit;                   // measures the layout again (a device was added or removed)
    string chatSideFilter = "";            // what is typed in the list's search box
    Action? chatSideRender;                // draws the list of conversations again (a message, a connection or a selection changed)
    TextBox? chatSideSearch;
    SizeChangedEventHandler? chatWorkspaceSize;
    SizeChangedEventHandler? chatScrollSize;   // the page area itself (below the window header) changed: the chat re-fits so it fills it exactly
    Microsoft.UI.Dispatching.DispatcherQueueTimer? chatSideTimer;   // many events in a short time (file progress) draw the list only once
    const double ChatWideFrom = 760;       // content width from which the list is shown next to the conversation

    static Brush ChatThemeBrush(string key, string fallback)
    {
        if (Application.Current.Resources.TryGetValue(key, out var v) && v is Brush b) return b;
        return (Brush)Application.Current.Resources[fallback];
    }

    /// every paired device and every healthy group as one list line, newest conversation first
    List<ChatListItem> ChatListItems()
    {
        var items = new List<ChatListItem>();
        foreach (var d in ChatDevices.All().Where(x => x.Approved))
        {
            var h = ChatStore.History(d.Id);
            var last = h.Count > 0 ? h[^1] : null;
            var preview = last == null ? (d.Platform == "android" ? "Android" : "Windows") : (last.View != 0 ? "One-view message" : (last.Mine ? "You: " : "") + ChatOneLine(last.Text));
            items.Add(new ChatListItem(d.Id, ChatProfiles.NameOf(d), preview, last?.Ts ?? 0, ChatReadMarks.Unread(d.Id, h.Select(m => (m.Id, m.Mine)).ToList()), ChatEngine.IsOnline(d.Id), false, d.Platform));
        }
        foreach (var g in ChatGroups.All().Where(x => ChatGroups.Intact(x)))
        {
            var key = "g:" + g.Id;
            var h = ChatGroupStore.History(g.Id);
            var last = h.Count > 0 ? h[^1] : null;
            string preview;
            if (last == null) preview = "Group  •  " + g.Members.Count + (g.Members.Count == 1 ? " device" : " devices");
            else if (last.View != 0) preview = "One-view message";
            else preview = (last.Mine ? "You" : ChatDeviceLabel(last.From, "Member")) + ": " + ChatOneLine(last.Text);
            items.Add(new ChatListItem(key, g.Name, preview, last == null ? 0 : (last.At > 0 ? last.At : last.Ts), ChatReadMarks.Unread(key, h.Select(m => (m.Id, m.Mine)).ToList()), false, true));
        }
        return items.OrderByDescending(i => i.Ts).ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string ChatOneLine(string text)
    {
        var t = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length > 70 ? t[..70] + "…" : t;
    }

    static string ChatSideTime(long ms)
    {
        if (ms <= 0) return "";
        var t = ChatLocal(ms); var days = (DateTime.Today - t.Date).Days;
        return days <= 0 ? t.ToString("t") : days < 7 ? t.ToString("ddd") : t.ToString("d");
    }

    /// before the first drawing of the page: decide the layout and open the newest conversation when the window is wide
    void ChatWorkspaceStart()
    {
        double w = 0; try { w = RootGrid.ActualWidth; } catch { }
        chatWide = w >= ChatWideFrom + 140;   // the tool page keeps its content at most 1000 wide, the navigation takes some of the window
        chatSideFilter = "";
        if (chatWide && openChatPeer == null)
        {
            try
            {
                if (!ChatNoDevices())   // with no paired device there is nothing to open: the pairing screen shows alone
                {
                    var all = ChatListItems();
                    var first = all.FirstOrDefault(i => i.Ts > 0) ?? all.FirstOrDefault(i => !i.Group) ?? all.FirstOrDefault();   // a paired device with no messages yet opens too
                    if (first != null) openChatPeer = first.Key;
                }
            }
            catch { }
        }
    }

    /// Local Chat uses the whole page area: no big centred title (it sits in the chat's own slim top bar), no side margins, no 1000 px limit.
    /// on=false gives the normal tool-page look back for the next tool.
    void ChatCompact(bool on)
    {
        try
        {
            ToolTitle.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            ToolBody.Margin = on ? new Thickness(8, 4, 8, 8) : new Thickness(12, 8, 12, 24);
            ToolBody.MaxWidth = on ? double.PositiveInfinity : 1000;
            ToolBody.Tag = on ? "compact" : null;
            if (!on) ToolBody.Width = double.NaN;
            FitBody(ToolScroll, ToolBody);
        }
        catch { }
    }

    /// the page and, next to it, the list of conversations (hidden when the window is narrow)
    FrameworkElement BuildChatWorkspace(FrameworkElement content)
    {
        ChatCompact(true);
        chatSideOn = chatWide && !chatPairOnly;
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        var sideCol = new ColumnDefinition { Width = chatWide && !chatPairOnly ? new GridLength(320) : new GridLength(0) };
        grid.ColumnDefinitions.Add(sideCol);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var side = new Grid { RowSpacing = 8, Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(14), Background = ChatPBar, Visibility = chatWide && !chatPairOnly ? Visibility.Visible : Visibility.Collapsed };
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        UpdateChatTheme();
        var headText = new TextBlock { Text = "Chats", Style = ChatRes("MiSubhead"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(headText, AutomationHeadingLevel.Level2);
        var search = new TextBox { PlaceholderText = "Search chats  (Ctrl+K)", MaxLength = 60, Text = chatSideFilter, CornerRadius = new CornerRadius(18) };
        AutomationProperties.SetName(search, "Search the list of chats by name or last message");
        search.TextChanged += (_, _) => { chatSideFilter = search.Text; chatSideRender?.Invoke(); };
        chatSideSearch = search;
        var manage = ChatIconButton("\uE710", "Devices & groups: pair a device, manage groups", () => ChatSelect(null), 36);
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(headText, 0); Grid.SetColumn(manage, 3);
        head.Children.Add(headText); head.Children.Add(manage);
        var list = new StackPanel { Spacing = 2 };
        var listScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
        Grid.SetRow(head, 0); Grid.SetRow(search, 1); Grid.SetRow(listScroll, 3);
        side.Children.Add(head); side.Children.Add(search); side.Children.Add(listScroll);

        chatSideRender = () =>
        {
            list.Children.Clear();
            List<ChatListItem> items;
            try { items = ChatListItems(); } catch { items = new(); }
            var q = chatSideFilter.Trim();
            if (q.Length > 0) items = items.Where(i => i.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.Preview.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
            UpdateChatTheme(); manage.Background = openChatPeer == null ? ChatPSel : ChatPClear;
            if (items.Count == 0) { list.Children.Add(new TextBlock { Text = q.Length > 0 ? "No chat matches." : "No paired devices yet. Use \"Devices & groups\" to add one.", Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6) }); return; }
            foreach (var it in items) list.Children.Add(ChatSideItem(it, it.Key == openChatPeer));
        };

        Grid.SetColumn(side, 0); Grid.SetColumn(content, 1);
        grid.Children.Add(side); grid.Children.Add(content);

        // slim top bar: the page title and BETA sit here, small, instead of a big centred heading above everything
        var barTitle = new TextBlock { Text = "Local Chat", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(barTitle, AutomationHeadingLevel.Level1);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Height = 36, Margin = new Thickness(6, 0, 6, 6) };
        bar.Children.Add(barTitle); bar.Children.Add(ChatBetaBadge());
        var shell = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(bar, 0); Grid.SetRow(grid, 1);
        shell.Children.Add(bar); shell.Children.Add(grid);

        // the layout follows the WINDOW (the page is centred and takes only the width of its content, so its own width cannot tell)
        void Fit(double windowW, double windowH)
        {
            var wide = windowW >= ChatWideFrom + 140;
            // fill the page area exactly (measured, not guessed from the window): the list and the conversation scroll inside, the page itself does not scroll
            double availH = ToolScroll.ActualHeight > 200 ? ToolScroll.ActualHeight - 14 : windowH - 120;
            double availW = ToolScroll.ActualWidth > 200 ? ToolScroll.ActualWidth - 20 : windowW - 100;
            shell.Height = wide ? Math.Max(420, availH) : double.NaN;
            shell.Width = wide ? Math.Max(700, availW) : double.NaN;
            try { FitBody(ToolScroll, ToolBody); } catch { }   // the chat uses the whole window; Back (top left) closes it
            if (!wide) ChatFitNarrow(windowW, windowH);
            var sideOn = wide && !chatPairOnly;   // no paired device: no list at all, only the pairing screen in the middle
            if (wide == chatWide && sideOn == chatSideOn) return;
            chatWide = wide; chatSideOn = sideOn; sideCol.Width = sideOn ? new GridLength(320) : new GridLength(0); side.Visibility = sideOn ? Visibility.Visible : Visibility.Collapsed;
            chatRender?.Invoke(); chatSideRender?.Invoke();
        }
        chatWorkspaceSize = (_, e) => Fit(e.NewSize.Width, e.NewSize.Height);
        RootGrid.SizeChanged += chatWorkspaceSize;
        chatScrollSize = (_, _) => Fit(RootGrid.ActualWidth, RootGrid.ActualHeight);   // the tool page becomes visible after this is built: measure again then
        ToolScroll.SizeChanged += chatScrollSize;
        chatSideFit = () => Fit(RootGrid.ActualWidth, RootGrid.ActualHeight);
        Fit(RootGrid.ActualWidth, RootGrid.ActualHeight);

        var find = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.K, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        find.Invoked += (_, a) => { if (chatWide) { search.Focus(FocusState.Keyboard); a.Handled = true; } };
        grid.KeyboardAccelerators.Add(find);

        chatSideRender();
        return shell;
    }

    Button ChatSideItem(ChatListItem it, bool selected)
    {
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 2 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var avatar = ChatAvatar(it.Title, 46, it.Group, it.Group ? null : it.Online, it.Platform, it.Group ? null : it.Key);
        var title = new TextBlock { Text = it.Title, FontSize = 15, FontWeight = it.Unread > 0 ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        var time = new TextBlock { Text = ChatSideTime(it.Ts), FontSize = 11, Foreground = it.Unread > 0 ? ChatPAccent : ChatPSub, VerticalAlignment = VerticalAlignment.Center };
        var sub = new TextBlock { Text = it.Preview, FontSize = 13, Foreground = ChatPSub, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(avatar, 0); Grid.SetRowSpan(avatar, 2); Grid.SetColumn(avatar, 0);
        Grid.SetRow(title, 0); Grid.SetColumn(title, 1); Grid.SetRow(time, 0); Grid.SetColumn(time, 2);
        Grid.SetRow(sub, 1); Grid.SetColumn(sub, 1);
        row.Children.Add(avatar); row.Children.Add(title); row.Children.Add(time); row.Children.Add(sub);
        if (it.Unread > 0)
        {
            var badge = new Border
            {
                CornerRadius = new CornerRadius(10), MinWidth = 20, Height = 20, Padding = new Thickness(6, 0, 6, 0), Background = ChatPAccent, HorizontalAlignment = HorizontalAlignment.Right,
                Child = new TextBlock { Text = it.Unread > 99 ? "99+" : it.Unread.ToString(), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = ChatPWhite }
            };
            Grid.SetRow(badge, 1); Grid.SetColumn(badge, 2); row.Children.Add(badge);
        }
        else if (!it.Group && !it.Online)   // a paired device that is away stays in the list, marked Offline, with its history
        {
            var off = new TextBlock { Text = "Offline", FontSize = 11, Foreground = ChatPSub, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(off, 1); Grid.SetColumn(off, 2); row.Children.Add(off);
        }
        var b = new Button
        {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 9, 10, 9), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(12),
            Background = selected ? ChatPSel : ChatPClear
        };
        var state = it.Group ? "group" : it.Online ? "online" : "offline";
        AutomationProperties.SetName(b, it.Title + ", " + state + (it.Unread > 0 ? ", " + it.Unread + " unread" : "") + (it.Preview.Length > 0 ? ", " + it.Preview : ""));
        ToolTipService.SetToolTip(b, it.Title);
        b.Click += (_, _) => ChatSelect(it.Key);
        return b;
    }

    /// null = the devices and groups page, otherwise the conversation with that device ("g:..." = a group)
    void ChatSelect(string? key)
    {
        openChatPeer = key;
        chatRender?.Invoke();
        chatSideRender?.Invoke();
    }

    Task ShowChatSafetyFromWorkspace(ChatDevice d) => ShowSafetyNumber(d);

    /// after every drawing of the page: names for the controls that have only a hint, and the list on the left follows
    void ChatWorkspaceAfter(StackPanel root)
    {
        ChatNames(root);
        chatSideFit?.Invoke();   // the list appears after the first device is paired and goes away with the last one
        ChatSideSoon();
    }

    /// gives screen readers a name for what has none: a text box is named by its hint, a button with only a picture by its tool tip
    static void ChatNames(UIElement e)
    {
        switch (e)
        {
            case TextBox tb:
                if (string.IsNullOrEmpty(AutomationProperties.GetName(tb)) && !string.IsNullOrEmpty(tb.PlaceholderText)) AutomationProperties.SetName(tb, tb.PlaceholderText);
                break;
            case Button b:
                if (b.Content is not string && string.IsNullOrEmpty(AutomationProperties.GetName(b)) && ToolTipService.GetToolTip(b) is string tip) AutomationProperties.SetName(b, tip);
                break;
            case Panel p:
                foreach (var c in p.Children) ChatNames(c);
                break;
            case Border br:
                if (br.Child != null) ChatNames(br.Child);
                break;
            case ScrollViewer sv:
                if (sv.Content is UIElement sc) ChatNames(sc);
                break;
        }
    }

    /// the list follows a message, a connection or a progress change, at most about twice a second
    void ChatSideSoon()
    {
        if (chatSideRender == null) return;
        try
        {
            chatSideTimer ??= DispatcherQueue.CreateTimer();
            if (chatSideTimer.IsRunning) return;
            chatSideTimer.Interval = TimeSpan.FromMilliseconds(500); chatSideTimer.IsRepeating = false;
            chatSideTimer.Tick -= ChatSideTick; chatSideTimer.Tick += ChatSideTick;
            chatSideTimer.Start();
        }
        catch { chatSideRender?.Invoke(); }
    }

    void ChatSideTick(Microsoft.UI.Dispatching.DispatcherQueueTimer t, object a) { try { chatSideRender?.Invoke(); } catch { } }

    void ChatWorkspaceStop()
    {
        try { chatSideTimer?.Stop(); } catch { }
        if (chatWorkspaceSize != null) { try { RootGrid.SizeChanged -= chatWorkspaceSize; } catch { } chatWorkspaceSize = null; }
        if (chatScrollSize != null) { try { ToolScroll.SizeChanged -= chatScrollSize; } catch { } chatScrollSize = null; }
        chatSideRender = null; chatSideFit = null; chatSideOn = false; chatPairOnly = false; chatWasPairOnly = false; chatSideSearch = null; chatSideFilter = ""; chatWide = false; chatNarrowConv = null;
        ChatCompact(false);
    }
}
