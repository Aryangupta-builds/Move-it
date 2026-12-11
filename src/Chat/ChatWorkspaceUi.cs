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

public sealed record ChatListItem(string Key, string Title, string Preview, long Ts, int Unread, bool Online, bool Group);

public sealed partial class MainWindow
{
    bool chatWide;                         // the window is wide enough for the two panes
    string chatSideFilter = "";            // what is typed in the list's search box
    Action? chatSideRender;                // draws the list of conversations again (a message, a connection or a selection changed)
    TextBox? chatSideSearch;
    SizeChangedEventHandler? chatWorkspaceSize;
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
            items.Add(new ChatListItem(d.Id, d.Nickname.Length > 0 ? d.Nickname : d.Name, preview, last?.Ts ?? 0, ChatReadMarks.Unread(d.Id, h.Select(m => (m.Id, m.Mine)).ToList()), ChatEngine.IsOnline(d.Id), false));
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
            try { var first = ChatListItems().FirstOrDefault(i => i.Ts > 0); if (first != null) openChatPeer = first.Key; } catch { }
        }
    }

    /// the page and, next to it, the list of conversations (hidden when the window is narrow)
    FrameworkElement BuildChatWorkspace(FrameworkElement content)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        var sideCol = new ColumnDefinition { Width = chatWide ? new GridLength(320) : new GridLength(0) };
        grid.ColumnDefinitions.Add(sideCol);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var side = new Grid { RowSpacing = 8, Margin = new Thickness(0, 0, 12, 0), Padding = new Thickness(16, 12, 16, 12), CornerRadius = new CornerRadius(14), Background = ChatPBar, Visibility = chatWide ? Visibility.Visible : Visibility.Collapsed };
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
        var beta = ChatBetaBadge();
        Grid.SetColumn(headText, 0); Grid.SetColumn(beta, 1); Grid.SetColumn(manage, 3);
        head.Children.Add(headText); head.Children.Add(beta); head.Children.Add(manage);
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

        // the layout follows the WINDOW (the page is centred and takes only the width of its content, so its own width cannot tell)
        void Fit(double windowW, double windowH)
        {
            var wide = windowW >= ChatWideFrom + 140;
            grid.Height = wide ? Math.Max(460, windowH - 190) : double.NaN;   // the list and the conversation scroll inside; the page itself does not grow without end
            grid.Width = wide ? Math.Clamp(windowW - 120, 700, 1400) : double.NaN;
            try { ToolBody.MaxWidth = wide ? 1440 : 1000; ToolCloseBtn.Visibility = wide ? Visibility.Collapsed : Visibility.Visible; FitBody(ToolScroll, ToolBody); } catch { }   // the chat uses the whole window; Back (top left) closes it
            if (!wide) ChatFitNarrow(windowW, windowH);
            if (wide == chatWide) return;
            chatWide = wide; sideCol.Width = wide ? new GridLength(320) : new GridLength(0); side.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            chatRender?.Invoke(); chatSideRender?.Invoke();
        }
        chatWorkspaceSize = (_, e) => Fit(e.NewSize.Width, e.NewSize.Height);
        RootGrid.SizeChanged += chatWorkspaceSize;
        Fit(RootGrid.ActualWidth, RootGrid.ActualHeight);

        var find = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.K, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        find.Invoked += (_, a) => { if (chatWide) { search.Focus(FocusState.Keyboard); a.Handled = true; } };
        grid.KeyboardAccelerators.Add(find);

        chatSideRender();
        return grid;
    }

    Button ChatSideItem(ChatListItem it, bool selected)
    {
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 2 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var avatar = ChatAvatar(it.Title, 46, it.Group, it.Group ? null : it.Online);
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
        var b = new Button
        {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 9, 10, 9), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(12),
            Background = selected ? ChatPSel : ChatPClear
        };
        var state = it.Group ? "group" : it.Online ? "connected" : "not connected";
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

    /// only the open conversation, in the wide layout. false = it is gone (removed device, deleted or locked group): the caller draws the normal page
    bool RenderChatFocus(StackPanel root, Action render)
    {
        var key = openChatPeer!;
        var card = new StackPanel { Spacing = 8 };
        string? newest;
        if (key.StartsWith("g:"))
        {
            var g = ChatGroups.All().FirstOrDefault(x => "g:" + x.Id == key);
            if (g == null || !ChatGroups.Intact(g)) return false;
            card.Children.Add(new TextBlock { Text = g.Name, Style = ChatRes("MiSubhead"), TextWrapping = TextWrapping.Wrap });
            card.Children.Add(new TextBlock { Text = "Group  •  " + g.Members.Count + (g.Members.Count == 1 ? " device" : " devices") + "  •  Key version " + g.Epoch, Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
            var settings = new Button { Content = "Group settings", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
            settings.Click += (_, _) => { openChatGroup = g.Id; ChatSelect(null); };
            card.Children.Add(settings);
            AddGroupConversation(card, g, render);
            newest = ChatGroupStore.History(g.Id) is { Count: > 0 } gh ? gh[^1].Id : null;
        }
        else
        {
            var d = ChatDevices.All().FirstOrDefault(x => x.Id == key && x.Approved);
            if (d == null) return false;
            card.Children.Add(new TextBlock { Text = d.Nickname.Length > 0 ? d.Nickname : d.Name, Style = ChatRes("MiSubhead"), TextWrapping = TextWrapping.Wrap });
            var presence = new TextBlock { Text = ChatPresenceText(d.Id), Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLiveSetting(presence, AutomationLiveSetting.Polite);   // a screen reader says when the device connects or goes away
            chatPresenceLabels[d.Id] = presence; card.Children.Add(presence);
            card.Children.Add(new TextBlock { Text = ChatSecurityText(d), Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var nick = new Button { Content = "Nickname", Style = ChatRes("MiButton") };
            nick.Click += async (_, _) => { await RenameChatDevice(d); render(); };
            var safety = new Button { Content = "Safety number", Style = ChatRes("MiButton") };
            safety.Click += async (_, _) => { await ShowChatSafetyFromWorkspace(d); render(); };
            row.Children.Add(nick); row.Children.Add(safety); card.Children.Add(row);
            AddChatConversation(card, d, render);
            newest = ChatStore.History(d.Id) is { Count: > 0 } dh ? dh[^1].Id : null;
        }
        ChatReadMarks.MarkRead(key, newest);   // what is on screen now counts as read
        root.Children.Add(new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(14), Background = ChatPBar, Child = card });
        return true;
    }

    Task ShowChatSafetyFromWorkspace(ChatDevice d) => ShowSafetyNumber(d);

    /// after every drawing of the page: names for the controls that have only a hint, and the list on the left follows
    void ChatWorkspaceAfter(StackPanel root)
    {
        ChatNames(root);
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
        chatSideRender = null; chatSideSearch = null; chatSideFilter = ""; chatWide = false; chatNarrowConv = null;
        try { ToolBody.MaxWidth = 1000; ToolCloseBtn.Visibility = Visibility.Visible; FitBody(ToolScroll, ToolBody); } catch { }
    }
}
