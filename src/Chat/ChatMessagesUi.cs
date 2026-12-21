using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Local Chat, messages (Phase 3 part 1): the conversation of ONE paired device, shown inside its card on the devices page.
// Phase 5A: copy a message (hover link, right-click / long-press menu, Copy selection), long messages are folded, Ctrl+Enter sends, the length is counted and a message that is too
// long is never cut silently. Phase 5B: search (one conversation, or all of them: ChatSearch.cs), earlier messages load in pages of 50, a day line between days, one wording for the delivery status,
// and Retry / Send again stays visible, is switched off while it sends and shows why it failed. Both devices need the chat page open or background receiving on. Messages travel encrypted (ChatCrypto.cs) and are saved encrypted (ChatVault.cs): the page says both, and only while it is true.
public sealed partial class MainWindow
{
    string? openChatPeer;                                   // the device whose conversation is open
    Action? chatRender;                                     // draws the devices page again (set by BuildChatDevicesPanel)
    Action<string>? chatChanged;                            // engine -> page
    Action<string>? chatPresence;                           // engine -> page: a device connected or disconnected
    readonly Dictionary<string, TextBlock> chatPresenceLabels = new();   // so only the label changes: nothing typed on the page is lost
    readonly Dictionary<string, string> chatDraft = new();  // text typed but not sent, so a new message does not wipe it
    const int ChatPage = 50;                                // messages shown per page; "Load earlier messages" adds one more page
    readonly Dictionary<string, int> chatShown = new();     // conversation -> how many of its newest messages are drawn
    readonly Dictionary<string, string> chatFocus = new();  // conversation -> the message to show in context (used once)
    readonly HashSet<string> chatRetrying = new();          // messages that are being sent again right now (the button stays, switched off)
    readonly Dictionary<string, string> chatFail = new();   // message ID -> why the last attempt to send it again failed (memory only)
    readonly HashSet<string> chatSearchOpen = new();        // conversations whose search box is open
    readonly Dictionary<string, ChatSearchState> chatSearches = new();   // search state per conversation ("*" = all); memory only, dropped when the page closes
    readonly List<TextBox> chatSearchBoxes = new();         // so a page redraw does not take the keyboard away while a search is typed
    bool chatSearchDirty;                                   // a change arrived while a search box had the focus: draw again afterwards

    void StartChatEngine()
    {
        chatChanged = peer => DispatcherQueue.TryEnqueue(() =>
        {
            ChatSideSoon();   // the list of conversations (preview, unread number) follows every conversation
            if (openChatPeer != peer) return;
            if (ChatSearchTyping()) { chatSearchDirty = true; return; }   // a search is being typed: the page is drawn again when the box loses the focus
            chatSearchDirty = false; chatRender?.Invoke();
        });
        ChatEngine.Changed += chatChanged;
        ChatEngine.EnterPage();
        chatPresence = peer => DispatcherQueue.TryEnqueue(() => { if (chatPresenceLabels.TryGetValue(peer, out var tb)) tb.Text = tb.Tag as string == "short" ? ChatShortPresence(peer) : ChatPresenceText(peer); ChatModeRefreshAll(); ChatSideSoon(); });
        ChatEngine.Presence += chatPresence;
        ChatModeStart();   // the live link pill, the countdown and an expiry follow by themselves (Phase 11)
        ChatEngine.Start(out var err);
        if (err.Length > 0) DispatcherQueue.TryEnqueue(async () => await Msg("Chat is not listening", err + " You can still send messages, but this laptop cannot receive them."));
    }

    void StopChatEngine()
    {
        ChatModeStop();
        ChatWorkspaceStop();
        if (chatChanged != null) ChatEngine.Changed -= chatChanged;
        if (chatPresence != null) ChatEngine.Presence -= chatPresence;
        chatChanged = null; chatPresence = null; openChatPeer = null;
        foreach (var st in chatSearches.Values) { try { st.Cts?.Cancel(); } catch { } }   // search results are only kept while the page is open
        chatSearches.Clear(); chatSearchOpen.Clear(); chatSearchBoxes.Clear(); chatFocus.Clear(); chatShown.Clear(); chatRetrying.Clear(); chatFail.Clear(); chatSearchDirty = false;
        ChatEngine.LeavePage();   // the listener keeps running when background receiving is on
    }

    static string ChatPresenceText(string peer) => ChatEngine.IsOnline(peer) ? "Connected, encrypted (device identity verified) · " + ChatEngine.LinkText(peer) + (ChatEngine.LinkOf(peer) is { } via ? " · over " + via : "") : "Not connected (messages wait and are sent when it connects, up to 24 hours)";

    static string ChatStatus(string s) => s switch { "sending" => "sending…", "sent" => "sent", "delivered" => "delivered", "failed" => "not sent", _ => "" };

    /// the bubbles of one device conversation (day chips, retry buttons, one-view notes): used by the old page and by the new conversation view
    StackPanel ChatDeviceMessageList(ChatDevice d, Action render)
    {
        var msgs = ChatStore.History(d.Id);
        chatFocus.Remove(d.Id, out var focusRef);
        if (focusRef != null) chatFromBottom[d.Id] = -1;   // opened from a search: show that message, not the bottom
        var shown = ChatShownCount(d.Id, msgs.Count, focusRef == null ? -1 : msgs.FindIndex(x => x.Id == focusRef));
        var hl = chatSearches.TryGetValue(d.Id, out var sst) && chatSearchOpen.Contains(d.Id) ? sst.Query : null;
        var list = new StackPanel { Spacing = 0, Margin = new Thickness(0, 8, 0, 0) };
        if (msgs.Count == 0) list.Children.Add(new TextBlock { Text = "No messages yet.", Style = ChatRes("MiCaption") });
        if (msgs.Count > shown) list.Children.Add(ChatEarlierButton(d.Id, shown, render));
        long lastDay = -1;
        var notes = ChatEngine.TransportNotes(d.Id); var ni = 0;   // "Switched to Global" / "Switched to Local": drawn in time order, local only, never sent to the device
        for (int i = msgs.Count - shown; i < msgs.Count; i++)
        {
            var m = msgs[i];
            while (ni < notes.Count && notes[ni].Ts <= m.Ts) AddChatNote(list, notes[ni++].Text);
            lastDay = AddChatDay(list, m.Ts, lastDay);
            var busy = chatRetrying.Contains(m.Id);
            if (m.Status != "failed") chatFail.Remove(m.Id);
            Button? retry = null;
            if (m.Mine && (m.Status == "failed" || busy))
            {
                var rb = new Button { Content = "Retry", Style = ChatRes("MiButton"), IsEnabled = !busy };
                rb.Click += async (_, _) =>
                {
                    rb.IsEnabled = false; chatRetrying.Add(m.Id); chatFail.Remove(m.Id);
                    string? err = null;
                    try { err = await ChatEngine.Retry(d.Id, m.Id); } finally { chatRetrying.Remove(m.Id); }
                    if (err != null) chatFail[m.Id] = err;   // shown once, under the message (no extra pop-up)
                    render();
                };
                retry = rb;
            }
            var why = m.Mine && m.Status == "failed" && chatFail.TryGetValue(m.Id, out var reason) ? "Not sent: " + reason : null;
            if (m.View != 0) { ChatAddRun(list, ChatViewBubble(d.Id, m, retry, why, render), m.Mine ? "me" : "other"); continue; }   // one-view: the text is never drawn in the list
            ChatAddRun(list, ChatBubble(null, m.Text, ChatTime(m.Ts) + ChatStatusSuffix(m.Mine, m.Status) + ChatDeletes(m), m.Mine, retry, why, m.Id == focusRef, hl, ChatTickOf(m.Mine, m.Status)), m.Mine ? "me" : "other");
        }
        while (ni < notes.Count) AddChatNote(list, notes[ni++].Text);
        return list;
    }

    /// a small centred line in the conversation that only this laptop shows (a change of transport). Words, not only colour; it is never sent to the other device.
    void AddChatNote(StackPanel list, string text)
    {
        var tb = new TextBlock { Text = text, FontSize = 12, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(tb, text + ". Note on this device only.");
        list.Children.Add(new Border { Tag = "note", Background = ChatPChip, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 3, 12, 3), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 4), Child = tb });
    }

    /// one tick = sent, two = delivered, two in the read colour = read (drawn by ChatTickShape); a message that is still sending, or failed, shows the word instead
    static string? ChatTickOf(bool mine, string s) => mine && (s == "sent" || s == "delivered" || s == "read") ? s : null;
    static string ChatStatusSuffix(bool mine, string s) => mine && ChatTickOf(mine, s) == null && ChatStatus(s).Length > 0 ? "  •  " + ChatStatus(s) : "";
    /// groups: one tick = at least one member has it, two = everybody has it (the words "delivered to 2 of 3" stay next to the time)
    static string? ChatGroupTick(GMsg m) => m.To.Count == 0 ? null : m.To.All(x => m.Acked.Contains(x)) ? "delivered" : m.To.Any(x => m.Acked.Contains(x)) ? "sent" : null;
    /// the time of day only: the date is on the day chip between the messages, not inside the bubble
    static string ChatTime(long ms) => ChatLocal(ms).ToString("t");
    /// the line under a one-view note: time, then the ticks
    static StackPanel ChatMetaRow(string stamp, string? tick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new TextBlock { Text = stamp, Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        if (tick != null) row.Children.Add(ChatTickShape.Make(tick, chatDarkFlag));
        return row;
    }

    void AddChatConversation(StackPanel card, ChatDevice d, Action render)
    {
        card.Children.Add(new TextBlock { Text = "Messages are sent only over an encrypted connection to this device (its identity is verified first, and every connection uses new keys). If no such connection can be made, nothing is sent. " + ChatSavedText(), Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        var ips = ChatPeers.Ips(d.Id);
        card.Children.Add(new TextBlock { Text = ips.Count == 0 ? "Address: not known yet" : "Address: " + string.Join(", ", ips), Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });

        card.Children.Add(ChatModeBar(d.Id, render));   // the same live link pill and swap as in the conversation header
        card.Children.Add(ChatLinkNotice(d.Id, render));
        card.Children.Add(ChatSearchToggle(d.Id, render));
        card.Children.Add(ChatDeviceMessageList(d, render));

        var send = new Button { Content = "Send", Style = ChatRes("MiPrimaryButton") };
        var (box, hint) = ChatComposer("Write a message", d.Id, send, true);
        send.Click += async (_, _) =>
        {
            var t = ChatNewlines(box.Text);
            if (string.IsNullOrWhiteSpace(t)) return;
            chatDraft[d.Id] = ""; box.Text = "";
            var err = await ChatEngine.SendText(d.Id, t);
            if (err != null) await Msg("Message not sent", err + "\n\nIt stays in the list: use Retry.");
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(send);
        row.Children.Add(ChatFileButton("Disappearing messages", async () =>
        {
            long[] secs = { 30, 60, 300, 3600, 86400, 604800 };
            var i = await PickChatTime("New messages disappear after delivery", new[] { "30 seconds", "1 minute", "5 minutes", "1 hour", "24 hours", "7 days" }, Math.Max(0, Array.IndexOf(secs, ChatStore.Timer(d.Id))));
            if (i >= 0) ChatStore.SetTimer(d.Id, secs[i]);
        }));
        row.Children.Add(ChatFileButton("Send as one-view", async () =>
        {
            var t = ChatNewlines(box.Text);
            if (string.IsNullOrWhiteSpace(t)) { await Msg("One-view message", "Write the message first, then choose Send as one-view."); return; }
            chatDraft[d.Id] = ""; box.Text = "";
            var (stored, err) = await ChatEngine.SendOneView(d.Id, t);
            if (err == null) return;
            if (!stored) { chatDraft[d.Id] = t; box.Text = t; await Msg("One-view message not sent", err + "\n\nYour text is back in the box."); }   // nothing was stored: the text is not lost
            else await Msg("Message not sent", err + "\n\nIt stays in the list: use Retry.");
        }));
        card.Children.Add(box); card.Children.Add(hint); card.Children.Add(row);
        // Phase 5: address, remote access and hosting time are not loose buttons any more; they are under a closed Advanced section, one line each
        card.Children.Add(ChatAdvancedSection("legacy:" + d.Id, "Advanced", "Address, remote access and hosting time",
            ChatInfoRow("\uE707", "Set address", ips.Count > 0 ? ips[0] : "Not known yet. Type the other device's IP address when it is not found by itself.", () => ChatSetAddress(d, render)),
            ChatInfoRow("\uE774", "Remote access", "Chat with this device over the internet, only while you allow it.", () => ChatRemoteDialog(d)),
            ChatInfoRow("\uE896", "Default hosting time", "How long this laptop keeps receiving after you send a file.", ChatPickHostingTime)));
        card.Children.Add(new TextBlock { Text = "One-view: the other person can open it once, then the text is erased on both devices (an unopened one is erased after 7 days). It is sent only while the other device is connected and runs a version that supports it. Move It blocks screenshots of its window while it is open where Windows allows it, but it cannot stop someone from photographing the screen or copying what they read.", Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        AddChatFiles(card, d);
    }

    // ---- one-view messages (Phase 8B) ----
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    /// while a one-view message is on screen the window is excluded from screenshots and screen recording (Windows 10 2004 or newer; older: the window shows black). false = Windows refused.
    bool ChatProtect(bool on)
    {
        try
        {
            var h = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (!on) return SetWindowDisplayAffinity(h, 0);
            return SetWindowDisplayAffinity(h, 0x11) || SetWindowDisplayAffinity(h, 0x1);   // WDA_EXCLUDEFROMCAPTURE, else WDA_MONITOR
        }
        catch { return false; }
    }

    /// a one-view message in the list: only a note and (for a received, unopened one) the Open button. Its text is not in the list, not copyable, not searched and not in a notification.
    Border ChatViewBubble(string peer, ChatMsg m, Button? retry, string? why, Action render)
    {
        var bubble = new StackPanel { Spacing = 4 };
        var title = m.View switch
        {
            1 => m.Mine ? "One-view message: not opened yet" : "One-view message",
            2 => "One-view message: opened, the text is erased",
            _ => "One-view message: erased, it was never opened"
        };
        bubble.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var stamp = ChatTime(m.Ts) + ChatStatusSuffix(m.Mine, m.Status);
        if (m.View == 1 && m.Expires > 0) { var at = ChatLocal(m.Expires); stamp += "  •  erased unopened on " + at.ToString("g"); }
        bubble.Children.Add(ChatMetaRow(stamp, ChatTickOf(m.Mine, m.Status)));
        if (m.View == 1 && !m.Mine)
        {
            var open = new Button { Content = "Open…", Style = ChatRes("MiPrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left };
            open.Click += async (_, _) => { open.IsEnabled = false; await OpenOneView(peer, m.Id); render(); };
            bubble.Children.Add(open);
        }
        if (why != null) bubble.Children.Add(new TextBlock { Text = why, Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        if (retry != null) bubble.Children.Add(retry);
        return new Border
        {
            Padding = new Thickness(12, 8, 12, 8), CornerRadius = ChatBubbleCorners(m.Mine), MaxWidth = 540,
            HorizontalAlignment = m.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = ChatBubbleBrush(m.Mine), RequestedTheme = ChatBubbleTheme(m.Mine),
            Child = bubble
        };
    }

    /// a one-view message in a group: only a note and (for a received, unopened one) the Open button. Its text is not in the list, not copyable, not searched and not in a notification.
    Border ChatGroupViewBubble(ChatGroup g, GMsg m, string who, string stamp, Button? again, string? why, Action render, string? tick = null)
    {
        var mine = m.From == ChatId.DeviceId();
        var bubble = new StackPanel { Spacing = 4 };
        bubble.Children.Add(new TextBlock { Text = who, Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        var title = mine
            ? (m.View == 1 ? "One-view message: sent, this laptop keeps the text only until everybody has it" : "One-view message: sent, the text is erased on this laptop")
            : m.View switch { 1 => "One-view message", 2 => "One-view message: opened, the text is erased", _ => "One-view message: erased, it was never opened" };
        bubble.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!mine && m.View == 1) { var left = ChatLocal(m.At + 7L * 86_400_000); stamp += "  •  erased unopened on " + left.ToString("g"); }
        bubble.Children.Add(ChatMetaRow(stamp, tick));
        if (!mine && m.View == 1)
        {
            var open = new Button { Content = "Open…", Style = ChatRes("MiPrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left };
            open.Click += async (_, _) => { open.IsEnabled = false; await OpenGroupOneView(g.Id, m.From, m.Id); render(); };
            bubble.Children.Add(open);
        }
        if (why != null) bubble.Children.Add(new TextBlock { Text = why, Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        if (again != null) bubble.Children.Add(again);
        return new Border
        {
            Padding = new Thickness(12, 8, 12, 8), CornerRadius = ChatBubbleCorners(mine), MaxWidth = 540,
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = ChatBubbleBrush(mine), RequestedTheme = ChatBubbleTheme(mine),
            Child = bubble
        };
    }

    /// asks, erases the stored text (ChatStore.Consume: saved BEFORE it is shown, so it cannot be opened twice), tells the sender, shows the text once.
    /// Capture blocking is switched on BEFORE the question, so the person knows if Windows refuses it BEFORE anything is erased.
    Task OpenOneView(string peer, string id) => OpenOneViewCore(() => ChatStore.Consume(peer, id), () => { _ = ChatEngine.NotifyViewed(peer, id); },   // if the sender cannot be reached now, it is told when the device connects
        "You can see it only once. When it opens, the text is erased from this laptop and the sender's copy is erased too. Nobody can open it again in Move It.");

    /// a one-view message of a group: this laptop's own copy is erased when it opens; the other members open theirs separately and the sender is not told who opened it
    Task OpenGroupOneView(string gid, string from, string id) => OpenOneViewCore(() => ChatGroupStore.Consume(gid, from, id), () => { },
        "You can see it only once. When it opens, the text is erased from this laptop. Every member opens their own copy, and the sender is not told who opened it. Nobody can open it again in Move It.");

    async Task OpenOneViewCore(Func<string?> consume, Action afterOpen, string explain)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        string? text = null; string problem = "";
        var protectedNow = ChatProtect(true);   // blocked from here until the text is closed again
        try
        {
            var note = explain;
            if (!protectedNow) note += "\n\nWindows could not block screenshots and screen recording of this window here. Anyone can capture or photograph the screen. Open it only if you accept that.";
            var ask = await new ContentDialog
            { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14), 
                Title = "Open this one-view message?",
                Content = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "Open", CloseButtonText = "Not now", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
            if (ask == ContentDialogResult.Primary)
            {
                text = consume();
                if (text == null) problem = "This message was already opened, it has expired, or this laptop could not save the change (then nothing was erased: try again).";
            }
            if (text != null)
            {
                afterOpen();
                var shown = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = false };
                text = null;   // the only copy left is the one on screen; it is cleared again when the dialog closes
                try
                {
                    var body = new StackPanel { Spacing = 8 };
                    body.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 360, Content = shown });
                    body.Children.Add(new TextBlock
                    {
                        Text = protectedNow ? "Screenshots and screen recording of this window are blocked while it is open. Someone can still photograph the screen." : "Windows could not block screenshots here. Anyone can still capture or photograph the screen.",
                        Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap
                    });
                    await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = "One-view message", Content = body, CloseButtonText = "Close", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
                }
                finally { shown.Text = ""; }   // the text is dropped from the screen element at once; a managed string cannot be wiped from memory (see the notes)
            }
        }
        finally { ChatProtect(false); text = null; dialogOpen = false; }
        if (problem.Length > 0) await Msg("Cannot open it", problem);
    }

    /// a one-view PICTURE (Phase 8D): asks, then ChatOneViewFiles.Take erases the sealed copy BEFORE the picture is shown from memory. It is never written to a folder or a temporary file.
    /// Capture blocking is switched on before the question, like for text, so the person knows if Windows refuses it before anything is erased.
    async Task OpenOneViewImage(string peer, string id)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        string problem = "";
        var protectedNow = ChatProtect(true);
        try
        {
            var note = "You can see this picture only once. When it opens, the sealed copy is erased from this laptop, so nobody can open it again in Move It. It is shown from memory only: nothing is saved as a file.";
            if (!protectedNow) note += "\n\nWindows could not block screenshots and screen recording of this window here. Anyone can capture or photograph the screen. Open it only if you accept that.";
            var ask = await new ContentDialog
            { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14), 
                Title = "Open this one-view picture?",
                Content = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "Open", CloseButtonText = "Not now", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
            if (ask == ContentDialogResult.Primary)
            {
                var taken = ChatOneViewFiles.Take(peer, id);
                if (taken == null) problem = "This picture was already opened, it has expired, or this laptop could not erase it (then nothing is shown: try again).";
                else
                {
                    var bytes = taken.Value.Image;
                    var img = new Image { MaxHeight = 420, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
                    Windows.Storage.Streams.InMemoryRandomAccessStream? ras = null;
                    try
                    {
                        ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                        using (var w = new Windows.Storage.Streams.DataWriter(ras)) { w.WriteBytes(bytes); await w.StoreAsync(); w.DetachStream(); }
                        ras.Seek(0);
                        var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                        await bmp.SetSourceAsync(ras);
                        img.Source = bmp;
                        Array.Clear(bytes);   // the encoded bytes are dropped; only what is on screen is left
                        var body = new StackPanel { Spacing = 8 };
                        body.Children.Add(img);
                        body.Children.Add(new TextBlock
                        {
                            Text = protectedNow ? "Screenshots and screen recording of this window are blocked while it is open. Someone can still photograph the screen." : "Windows could not block screenshots here. Anyone can still capture or photograph the screen.",
                            Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap
                        });
                        await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = "One-view picture", Content = body, CloseButtonText = "Close", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { problem = "The picture could not be shown. It has been erased from this laptop, so ask the sender to send it again."; }
                    finally { img.Source = null; ras?.Dispose(); Array.Clear(bytes); }
                }
            }
        }
        finally { ChatProtect(false); dialogOpen = false; }
        if (problem.Length > 0) await Msg("Cannot open it", problem);
    }

    // ---- background receiving (opt-in): the chat listener also runs when the chat page is closed ----
    bool chatTrayTemp;   // the tray icon was added only to keep chat receiving while the window is closed

    void InitChatBackground()
    {
        ChatEngine.MessageArrived += peer => DispatcherQueue.TryEnqueue(() => ChatArrived(peer));
        ChatEngine.BackgroundChanged += () => DispatcherQueue.TryEnqueue(ChatBackgroundChanged);
        ChatEngine.BackgroundEnding += () => Toasts.ChatEnding();
        Toasts.MoreChatRequested += () => DispatcherQueue.TryEnqueue(() => { if (ChatEngine.BackgroundActive) ChatEngine.StartBackground(60, out _); });
        ChatEngine.BackgroundExpired += () => Toasts.ChatInfo("Chat stopped receiving", "The time you chose is over. Open Local Chat to turn it on again.");
        Toasts.StopChatRequested += () => DispatcherQueue.TryEnqueue(() => ChatEngine.StopBackground());
        InitChatFiles();
        ChatEngine.ResumeBackground();   // only a choice of "until I stop it" comes back
    }

    // a notification without the text of the message (a notification can be read by anyone who sees the screen)
    void ChatArrived(string peer)
    {
        if (openChatPeer == peer && AppWindow.IsVisible) return;   // its conversation is on screen
        if (!peer.StartsWith("g:") && ChatStore.Muted(peer)) return;   // Mute (Phase 5)
        var d = ChatDevices.Get(peer);
        var gname = peer.StartsWith("g:") ? ChatGroups.Get(peer[2..])?.Name : null;
        Toasts.ChatMessage(gname != null ? "group \"" + gname + "\"" : d == null ? "a device" : (ChatProfiles.NameOf(d)));
    }

    static string ChatBackgroundText()
    {
        var u = ChatEngine.BackgroundUntil;
        if (u == 1) return "until the file transfer finishes";
        return u == long.MaxValue ? "until you stop it" : "until " + DateTimeOffset.FromUnixTimeMilliseconds(u).LocalDateTime.ToString("t");
    }

    void ChatBackgroundChanged()
    {
        if (ChatEngine.BackgroundActive) Toasts.ChatOn(ChatBackgroundText() + ". Messages travel encrypted.");
        else { Toasts.ChatOff(); AfterChatBackground(); }
        if (chatChanged != null) chatRender?.Invoke();   // the page is open: show the new state
    }

    // closing the window while chat receives in the background: Move It hides in the tray and keeps receiving (the same as an open share link)
    bool KeepForChat(Microsoft.UI.Windowing.AppWindowClosingEventArgs e)
    {
        if (exitRequested || closeConfirmed || !ChatEngine.BackgroundActive) return false;
        if (tray is { Visible: false }) { tray.Show(); if (tray.Visible && !cfg.TrayEnabled) chatTrayTemp = true; }
        if (tray is not { Visible: true }) return false;   // no tray: closing ends Move It and with it the receiving
        e.Cancel = true; AppWindow.Hide();
        return true;
    }

    // chat receiving ended: if the window was hidden only because of it, Move It has nothing left to do
    void AfterChatBackground()
    {
        if (!chatTrayTemp) return;
        if (lshare != null && !lshare.Stopped && !lshare.IsExpired) return;   // a share link still needs the tray
        chatTrayTemp = false;
        if (cfg.TrayEnabled) return;
        if (AppWindow.IsVisible) { tray?.Hide(); return; }
        if (rxReceiving || Sending || queueRunning || bgBusy) { tray?.Hide(); AppWindow.Show(); Activate(); return; }
        exitRequested = true; Close();
    }

    static string ChatDurationFile => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat-duration.txt");
    static int LastChatDuration()
    {
        try { if (int.TryParse(File.ReadAllText(ChatDurationFile), out var i) && i is >= 0 and <= 4) return i; } catch { }
        return 2;
    }

    /// when this device will erase the message (its own stored time; the other device is not needed)
    static string ChatDeletes(ChatMsg m)
    {
        if (m.Ttl <= 0) return "";
        var after = m.Ttl < 60 ? m.Ttl + " sec" : m.Ttl < 3600 ? m.Ttl / 60 + " min" : m.Ttl < 86400 ? m.Ttl / 3600 + " hour" : m.Ttl / 86400 + " day";
        if (m.Expires <= 0) return "  •  deletes " + after + " after delivery";
        var at = DateTimeOffset.FromUnixTimeMilliseconds(m.Expires).LocalDateTime;
        return "  •  deletes at " + at.ToString(at.Date == DateTime.Today ? "T" : "g") + " (" + after + ")";
    }

    void AddChatBackground(StackPanel root, Action render)
    {
        bool on = ChatEngine.BackgroundActive;
        root.Children.Add(new TextBlock { Text = "Receive when this page is closed", Style = ChatRes("MiSubhead"), Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(new TextBlock { Text = on ? "On: receiving " + ChatBackgroundText() + "." : "Off: this laptop only receives messages while this page is open.", Style = ChatRes("MiBody"), TextWrapping = TextWrapping.Wrap });
        root.Children.Add(new TextBlock { Text = "It works while Move It is running: closing the window hides it in the tray. It stops by itself when the time ends, and a notification can stop it. It does not work when Move It is closed or the laptop is off. Messages travel encrypted. " + ChatSavedText(), Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        var b = new Button { Content = on ? "Stop receiving in the background" : "Receive in the background…", Style = ChatRes(on ? "MiButton" : "MiPrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += async (_, _) =>
        {
            if (ChatEngine.BackgroundActive) { ChatEngine.StopBackground(); render(); return; }
            if (dialogOpen) return;
            dialogOpen = true;
            try
            {
                var combo = new ComboBox { ItemsSource = new[] { "15 minutes", "30 minutes", "1 hour", "2 hours", "Until I stop it" }, SelectedIndex = LastChatDuration(), HorizontalAlignment = HorizontalAlignment.Stretch };
                var r = await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = "How long should this laptop keep receiving?", Content = combo, PrimaryButtonText = "Start", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
                if (r != ContentDialogResult.Primary) return;
                var minutes = new[] { 15, 30, 60, 120, 0 }[Math.Max(0, combo.SelectedIndex)];
                try { File.WriteAllText(ChatDurationFile, combo.SelectedIndex.ToString()); } catch { }
                dialogOpen = false;
                if (!ChatEngine.StartBackground(minutes, out var err)) await Msg("Could not start", err);
                render();
            }
            finally { dialogOpen = false; }
        };
        root.Children.Add(b);
        AddChatSearchAll(root, render);
    }

    // ---- message actions and composer (Phase 5A) ----
    const int ChatCollapseAt = 800;   // a longer message is folded to 10 lines; "Show the whole message" opens it. Copy always copies all of it.

    /// copies text for the person. It is kept out of the Windows clipboard history and the cloud clipboard (a private message should not be stored there). false = it did not work.
    static bool ChatCopy(string text)
    {
        try
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(dp, new Windows.ApplicationModel.DataTransfer.ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
            return true;
        }
        catch { return false; }
    }

    /// a Windows text box ends a line with a single CR; every other device (and the saved text) uses LF, so a multi-line message looks the same on Android
    static string ChatNewlines(string t) => t.Replace("\r\n", "\n").Replace('\r', '\n');

    // the right-click / touch-and-hold menu. What is selected is read when the menu opens (opening it must not lose it).
    static MenuFlyout ChatMenu(TextBlock tb, string text)
    {
        var menu = new MenuFlyout();
        var sel = "";
        var copy = new MenuFlyoutItem { Text = "Copy message", Icon = new SymbolIcon(Symbol.Copy) };
        var all = new MenuFlyoutItem { Text = "Copy whole message", Visibility = Visibility.Collapsed };
        var pick = new MenuFlyoutItem { Text = "Select all text" };
        menu.Opening += (_, _) =>
        {
            sel = tb.SelectedText ?? "";
            copy.Text = sel.Length > 0 ? "Copy selection" : "Copy message";
            all.Visibility = sel.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        copy.Click += (_, _) => ChatCopy(sel.Length > 0 ? sel : text);
        all.Click += (_, _) => ChatCopy(text);
        pick.Click += (_, _) => tb.SelectAll();
        menu.Items.Add(copy); menu.Items.Add(all); menu.Items.Add(pick);
        return menu;
    }

    /// one message: the text (a long one is folded), a line with time and status, a Copy link that shows on hover or keyboard focus, the right-click menu, and an optional action button (Retry / Send again)
    Border ChatBubble(string? who, string text, string stamp, bool mine, Button? extra, string? note = null, bool found = false, string? highlight = null, string? tick = null)
    {
        var bubble = new StackPanel { Spacing = 2 };
        if (who != null && !mine) bubble.Children.Add(new TextBlock { Text = who, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Foreground = ChatHue(who), TextWrapping = TextWrapping.Wrap });   // a member of a group: its own colour
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = false, FontSize = 14.5 };   // no manual selecting: the Copy button on hover copies the whole message
        var q = found && highlight != null ? ChatSearch.Prepare(highlight) : "";
        if (q.Length > 0 && ChatSearch.Nfc(text) == text) ChatRuns(tb, text, q); else tb.Text = text;   // the match is marked only in the message that was opened from a search
        tb.ContextFlyout = ChatMenu(tb, text);
        bubble.Children.Add(tb);
        if (text.Length > ChatCollapseAt)
        {
            tb.MaxLines = 10; tb.TextTrimming = TextTrimming.CharacterEllipsis;
            var more = new HyperlinkButton { Content = "Show the whole message", Padding = new Thickness(0) };
            more.Click += (_, _) => { var fold = tb.MaxLines == 0; tb.MaxLines = fold ? 10 : 0; more.Content = fold ? "Show the whole message" : "Show less"; };
            bubble.Children.Add(more);
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };   // time and ticks at the bottom right, like WhatsApp
        row.Children.Add(new TextBlock { Text = stamp, Style = ChatRes("MiCaption"), FontSize = 11.5, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center });
        if (tick != null) row.Children.Add(ChatTickShape.Make(tick, chatDarkFlag));
        bubble.Children.Add(row);
        // Copy button: appears in the top right corner while the pointer is over the message (or the button has keyboard focus); one click copies the whole message
        var copyIcon = new FontIcon { Glyph = "\uE8C8", FontSize = 13 };
        var copyBtn = new Button
        {
            Content = copyIcon, Width = 28, Height = 28, Padding = new Thickness(0), CornerRadius = new CornerRadius(14),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -6, 0),
            Opacity = 0, IsHitTestVisible = false, Background = ChatBubbleBrush(mine)
        };
        AutomationProperties.SetName(copyBtn, "Copy message");
        ToolTipService.SetToolTip(copyBtn, "Copy message");
        copyBtn.Click += (_, _) =>
        {
            var ok = ChatCopy(text);
            copyIcon.Glyph = ok ? "\uE73E" : "\uE711";
            ToolTipService.SetToolTip(copyBtn, ok ? "Copied" : "Could not copy");
            _ = Task.Delay(1500).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => { copyIcon.Glyph = "\uE8C8"; ToolTipService.SetToolTip(copyBtn, "Copy message"); }));
        };
        var content = new Grid(); content.Children.Add(bubble); content.Children.Add(copyBtn);
        if (note != null) bubble.Children.Add(new TextBlock { Text = note, Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        if (extra != null) bubble.Children.Add(extra);
        var border = new Border
        {
            Padding = new Thickness(12, 8, 12, 6), CornerRadius = ChatBubbleCorners(mine), MaxWidth = 540, MinWidth = 64,
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = ChatBubbleBrush(mine), RequestedTheme = ChatBubbleTheme(mine),
            Child = content
        };
        void Show(bool on) { copyBtn.Opacity = on ? 1 : 0; copyBtn.IsHitTestVisible = on; }
        border.PointerEntered += (_, _) => Show(true);
        border.PointerExited += (_, _) => { if (copyBtn.FocusState == FocusState.Unfocused) Show(false); };
        copyBtn.GotFocus += (_, _) => Show(true);
        copyBtn.LostFocus += (_, _) => Show(false);
        border.ContextFlyout = ChatMenu(tb, text);
        if (found)
        {
            if (ChatBrush("AccentFillColorDefaultBrush") is { } ab) { border.BorderBrush = ab; border.BorderThickness = new Thickness(2); }   // the message that was opened from a search
            border.Loaded += (_, _) => { try { border.StartBringIntoView(); } catch { } };
        }
        return border;
    }

    // ---- time, pages, search (Phase 5B) ----
    static DateTime ChatLocal(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

    /// the time for today, the date and the time for an older message
    static string ChatStamp(long ms) { var t = ChatLocal(ms); return t.Date == DateTime.Today ? t.ToString("t") : t.ToString("g"); }

    static string ChatDayText(long ms)
    {
        var d = ChatLocal(ms).Date;
        return d == DateTime.Today ? "Today" : d == DateTime.Today.AddDays(-1) ? "Yesterday" : d.ToString("D");
    }

    /// a centred line when the day changes; returns the day of this message
    long AddChatDay(StackPanel list, long ms, long lastDay)
    {
        var day = ChatLocal(ms).Date.Ticks;
        if (day != lastDay) list.Children.Add(new Border { Background = ChatPChip, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 3, 12, 3), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 4), Child = new TextBlock { Text = ChatDayText(ms), FontSize = 12 } });   // a round "Today" chip
        return day;
    }

    /// how many of the newest messages to draw: at least one page, more after "Load earlier messages", and enough to reach a message that is opened from a search
    int ChatShownCount(string key, int total, int focusIndex)
    {
        chatShown.TryGetValue(key, out var n);
        if (n < ChatPage) n = ChatPage;
        if (focusIndex >= 0) n = Math.Max(n, (total - focusIndex + 10 + ChatPage - 1) / ChatPage * ChatPage);
        chatShown[key] = n;
        return Math.Min(n, total);
    }

    Button ChatEarlierButton(string key, int shown, Action render)
    {
        var b = new Button { Content = "Load earlier messages", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) => { chatShown[key] = shown + ChatPage; render(); };
        return b;
    }

    static Brush? ChatBrush(string key)
    {
        try { return Application.Current.Resources.TryGetValue(key, out var o) ? o as Brush : null; }
        catch { return null; }
    }

    /// [text] with every match of [q] in bold (and in the accent text colour when the theme has one). Only used when the text is already in normal form C, so the positions fit.
    static void ChatRuns(TextBlock tb, string text, string q)
    {
        var accent = ChatBrush("AccentTextFillColorPrimaryBrush");
        int pos = 0;
        foreach (var (start, len) in ChatSearch.Spans(text, q))
        {
            if (start > pos) tb.Inlines.Add(new Run { Text = text.Substring(pos, start - pos) });
            var r = new Run { Text = text.Substring(start, len), FontWeight = Microsoft.UI.Text.FontWeights.Bold };
            if (accent != null) r.Foreground = accent;
            tb.Inlines.Add(r);
            pos = start + len;
        }
        if (pos < text.Length) tb.Inlines.Add(new Run { Text = text.Substring(pos) });
    }

    bool ChatSearchTyping() { chatSearchBoxes.RemoveAll(b => b.XamlRoot == null); return chatSearchBoxes.Any(b => b.FocusState != FocusState.Unfocused); }

    /// the "Search" button of a conversation and, when it is open, its search box and results
    UIElement ChatSearchToggle(string key, Action render)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        var open = chatSearchOpen.Contains(key);
        var b = new Button { Content = open ? "Close search" : "Search", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) =>
        {
            if (open) { chatSearchOpen.Remove(key); if (chatSearches.Remove(key, out var old)) { try { old.Cts?.Cancel(); } catch { } } }   // closing drops the results
            else chatSearchOpen.Add(key);
            render();
        };
        panel.Children.Add(b);
        if (open) panel.Children.Add(BuildChatSearch(key, render));
        return panel;
    }

    /// "Search all messages" (every conversation on this laptop). It is drawn from the Receive-in-background part at the top of the page, so the devices page file stays as it is.
    void AddChatSearchAll(StackPanel root, Action render)
    {
        root.Children.Add(new TextBlock { Text = "Search all messages", Style = ChatRes("MiSubhead"), Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(BuildChatSearch("*", render));
    }

    StackPanel BuildChatSearch(string key, Action render)
    {
        if (!chatSearches.TryGetValue(key, out var st)) chatSearches[key] = st = new ChatSearchState();
        var panel = new StackPanel { Spacing = 6 };
        var box = new TextBox { Text = st.Query, PlaceholderText = key == "*" ? "Search all conversations" : "Search this conversation", MaxLength = ChatSearch.MaxQuery };
        var find = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.F, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        box.Tag = key;
        find.Invoked += (_, e) =>   // Ctrl+F: the open conversation's search box first, else "all conversations"
        {
            var one = chatSearchBoxes.LastOrDefault(b => b.IsLoaded && b.Tag as string != "*");
            e.Handled = (one ?? box).Focus(FocusState.Keyboard);
        };
        box.KeyboardAccelerators.Add(find);
        box.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        var status = new TextBlock { Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap };
        var results = new StackPanel { Spacing = 6 };
        panel.Children.Add(box); panel.Children.Add(status); panel.Children.Add(results);
        if (chatSearchBoxes.Count > 40) chatSearchBoxes.RemoveRange(0, 20);   // old boxes of earlier redraws (they are also dropped when a change arrives)
        chatSearchBoxes.Add(box);

        void Show()
        {
            results.Children.Clear();
            var r = st.Result;
            if (st.Query.Trim().Length == 0) { status.Text = "Searches the messages saved on this laptop. Nothing is sent anywhere and no search list is kept: the results are dropped when you close this page."; return; }
            if (st.Failed) { status.Text = "The search did not work. Try again."; return; }
            if (r == null) { status.Text = st.Busy ? "Searching…" : ""; return; }
            if (r.Locked) { status.Text = "Saved messages are LOCKED: the key of this Windows account could not be opened, so nothing can be searched. Nothing was changed."; return; }
            if (r.Hits.Count == 0) { status.Text = st.Busy ? "Searching…" : "No message found."; return; }
            status.Text = (r.More ? "Showing the newest " + r.Hits.Count + " matches. Type more to narrow it down." : r.Hits.Count + (r.Hits.Count == 1 ? " match" : " matches")) + (st.Busy ? "  (searching…)" : "");
            foreach (var h in r.Hits) results.Children.Add(ChatHitRow(h, st.Query, key == "*", render));
        }
        st.Refresh = Show;

        box.TextChanged += (_, _) =>
        {
            st.Query = box.Text;
            try { st.Cts?.Cancel(); } catch { }
            st.Failed = false;
            if (box.Text.Trim().Length == 0) { st.Result = null; st.Busy = false; Show(); return; }
            var cts = new CancellationTokenSource(); st.Cts = cts; st.Busy = true; Show();
            _ = RunChatSearch(st, key, box.Text, cts);
        };
        box.LostFocus += (_, _) =>
        {
            if (!chatSearchDirty) return;
            chatSearchDirty = false;
            _ = Task.Delay(500).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => { if (!ChatSearchTyping()) chatRender?.Invoke(); }));   // a short wait, so a tap on a result is not lost to the redraw
        };
        Show();
        return panel;
    }

    // waits a moment while the person is still typing (debounce), then reads the history on a background thread; the page only gets the result
    async Task RunChatSearch(ChatSearchState st, string key, string text, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(300, cts.Token);
            var only = key == "*" ? null : key;
            var res = await Task.Run(() => ChatSearch.Run(text, only, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            st.Result = res; st.Busy = false; st.Refresh?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (cts.IsCancellationRequested) return;
            st.Result = null; st.Busy = false; st.Failed = true; st.Refresh?.Invoke();   // no detail is kept: the query and the messages are never logged
        }
    }

    Border ChatHitRow(ChatHit h, string query, bool showConversation, Action render)
    {
        var g = h.Key.StartsWith("g:") ? ChatGroups.Get(h.Key[2..]) : null;
        var dev = g == null ? ChatDevices.Get(h.Key) : null;
        var devName = dev == null ? "a device" : ChatProfiles.NameOf(dev);
        var who = h.Mine ? "You" : g != null ? ChatDeviceLabel(h.From, GroupRules.Find(g, h.From)?.Name ?? "A device that left the group") : devName;
        var head = who + (showConversation ? "  •  " + (g != null ? "group \"" + g.Name + "\"" : devName) : "") + "  •  " + ChatStamp(h.Time);
        var col = new StackPanel { Spacing = 2 };
        col.Children.Add(new TextBlock { Text = head, Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        var snip = new TextBlock { TextWrapping = TextWrapping.Wrap };
        ChatRuns(snip, h.Snippet, ChatSearch.Prepare(query));
        col.Children.Add(snip);
        var open = new Button { Content = "Open in context", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        open.Click += (_, _) => { chatFocus[h.Key] = h.Ref; openChatPeer = h.Key; render(); };
        col.Children.Add(open);
        return new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(10), Background = ChatPChip, Child = col };
    }

    TextBox? chatTypeBox; bool chatTypeHooked;

    // like WhatsApp: with a conversation open, typing goes to the message box without clicking it first
    void ChatTypeToFocus(TextBox box)
    {
        chatTypeBox = box;
        box.Loaded += (_, _) => { if (ChatMayTakeFocus(box)) box.Focus(FocusState.Programmatic); };
        if (chatTypeHooked) return; chatTypeHooked = true;
        // the typed character itself is moved into the box (CharacterReceived), so the first letter is never lost and nothing has to be clicked
        RootGrid.CharacterReceived += (_, e) =>
        {
            if (chatTypeBox is not { } b || e.Handled) return;
            var c = e.Character;
            if (char.IsControl(c) || !ChatMayTakeFocus(b)) return;   // Ctrl+key, Enter, Tab, Esc: untouched
            if (c == ' ' && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(b.XamlRoot) is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return;   // Space presses a focused button
            b.Focus(FocusState.Programmatic);
            b.Text += c; b.SelectionStart = b.Text.Length;
            e.Handled = true;
        };
        // a click on empty space can leave nothing focused: the box gets the focus back
        RootGrid.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (chatTypeBox is { } b && ChatMayTakeFocus(b) && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(b.XamlRoot) == null) b.Focus(FocusState.Programmatic);
        })), true);
    }

    bool ChatMayTakeFocus(TextBox box)
    {
        if (!box.IsLoaded || !box.IsEnabled || box.XamlRoot == null) return false;
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(box.XamlRoot).Count > 0) return false;
        for (DependencyObject? d = box; d != null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
            if (d is UIElement { Visibility: Visibility.Collapsed }) return false;
        return Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(box.XamlRoot) is not (TextBox or PasswordBox or RichEditBox or ComboBox or AutoSuggestBox);
    }

    /// the message box: Enter starts a new line, Ctrl+Enter sends (a plain Enter would also fire while a Hindi or other input method is still composing a word). The length is counted in the
    /// same unit the limit uses; a message over the limit is not cut: Send stays off and the line below says by how much. The draft is kept per conversation.
    (TextBox Box, TextBlock Hint) ChatComposer(string placeholder, string draftKey, Button send, bool allowed)
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 220, PlaceholderText = placeholder, Text = chatDraft.TryGetValue(draftKey, out var dr) ? dr : "" };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Hidden);
        var hint = new TextBlock { Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap };
        void Update()
        {
            chatDraft[draftKey] = box.Text;
            var n = box.Text.Length;
            var over = n > ChatEngine.MaxText;
            send.IsEnabled = allowed && !over;
            hint.Text = over
                ? "This message is " + (n - ChatEngine.MaxText).ToString("N0") + " characters too long (limit " + ChatEngine.MaxText.ToString("N0") + "). Shorten it to send it."
                : (n > ChatEngine.MaxText * 8 / 10 ? n.ToString("N0") + " of " + ChatEngine.MaxText.ToString("N0") + " characters. " : "") + "Ctrl+Enter sends. Enter starts a new line.";
        }
        box.TextChanged += (_, _) => Update();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (!ctrl) return;
            e.Handled = true;
            if (send.IsEnabled) new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(send).Invoke();
        };
        Update();
        ChatTypeToFocus(box);
        return (box, hint);
    }

    // ---- group conversation (Phase 3, part 2B) ----
    static string GroupStatus(ChatGroup g, GMsg m)
    {
        if (m.To.Count == 0) return "";
        var hub = ChatHost.HubOf(g); var who = hub == g.OwnerId ? "owner" : "host";
        if (hub == ChatId.DeviceId()) return "delivered to " + m.Acked.Count(x => m.To.Contains(x)) + " of " + m.To.Count;
        if (!m.Acked.Contains(hub)) return "waiting for the " + who;
        var others = g.Members.Where(x => x.Id != ChatId.DeviceId() && x.Id != hub).Select(x => x.Id).ToList();
        if (others.Count == 0) return "delivered to the " + who;
        return "delivered to the " + who + " and to " + others.Count(x => m.Rcpt?.ContainsKey(x) ?? false) + " of " + others.Count + " other members";
    }

    /// what the group's timer policy allows, in words
    static string GroupTimerText(ChatGroup g) =>
        g.TtlMask == 0 ? "every timer is allowed." : "allowed: " + string.Join(", ", Enumerable.Range(0, GroupTtl.Options.Length).Where(i => (g.TtlMask & (1 << i)) != 0).Select(i => GroupTtl.Labels[i].ToLowerInvariant())) + ".";

    /// when a disappearing group message is erased on this laptop
    static string GroupDeletes(GMsg m)
    {
        if (m.View != 0 || (m.Ttl <= 0 && m.Exp <= 0)) return "";
        if (m.Text.Length == 0) return "  •  disappeared";
        if (m.Exp <= 0) return "";
        if (m.Mine && m.To.Any(x => !m.Acked.Contains(x))) return "  •  deletes " + GroupTtl.Labels[Math.Max(0, Array.IndexOf(GroupTtl.Options, m.Ttl))].ToLowerInvariant() + " after everybody has it";
        var at = DateTimeOffset.FromUnixTimeMilliseconds(m.Exp).LocalDateTime;
        return "  •  deletes at " + at.ToString(at.Date == DateTime.Today ? "T" : "g");
    }

    /// the bubbles of one group conversation: used by the old page and by the new conversation view
    StackPanel ChatGroupMessageList(ChatGroup g, Action render)
    {
        var key = "g:" + g.Id; var me = ChatId.DeviceId();
        var msgs = ChatGroupStore.History(g.Id);
        chatFocus.Remove(key, out var focusRef);
        if (focusRef != null) chatFromBottom[key] = -1;
        var shown = ChatShownCount(key, msgs.Count, focusRef == null ? -1 : msgs.FindIndex(x => ChatSearch.GroupRef(x.From, x.Id) == focusRef));
        var hl = chatSearches.TryGetValue(key, out var sst) && chatSearchOpen.Contains(key) ? sst.Query : null;
        var list = new StackPanel { Spacing = 0, Margin = new Thickness(0, 8, 0, 0) };
        if (msgs.Count == 0) list.Children.Add(new TextBlock { Text = "No messages yet.", Style = ChatRes("MiCaption") });
        if (msgs.Count > shown) list.Children.Add(ChatEarlierButton(key, shown, render));
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long lastDay = -1; string? lastRun = null;
        for (int i = msgs.Count - shown; i < msgs.Count; i++)
        {
            var m = msgs[i];
            var mine = m.From == me;
            var at = Math.Min(m.Ts, m.At);   // the earlier of the sender's time and the time it arrived here
            var dayBefore = lastDay;
            lastDay = AddChatDay(list, at, lastDay);
            if (lastDay != dayBefore) lastRun = null;   // a new day starts a new run
            var busy = chatRetrying.Contains(m.Id);
            var open = mine && m.To.Any(x => !m.Acked.Contains(x)) && !(m.View == 0 && m.Exp > 0 && m.Text.Length == 0);   // an erased disappearing message is not sent again
            if (!open) chatFail.Remove(m.Id);
            Button? again = null;
            if (mine && ((open && now - m.At > 10_000) || busy))
            {
                var ab = new Button { Content = "Send again", Style = ChatRes("MiButton"), IsEnabled = !busy };
                ab.Click += async (_, _) =>
                {
                    ab.IsEnabled = false; chatRetrying.Add(m.Id); chatFail.Remove(m.Id);
                    string? err = null;
                    try { err = await ChatEngine.RetryGroup(g.Id, m.Id); } finally { chatRetrying.Remove(m.Id); }
                    if (err != null) chatFail[m.Id] = err;
                    render();
                };
                again = ab;
            }
            var why = open && chatFail.TryGetValue(m.Id, out var reason) ? "Not delivered to everybody yet: " + reason : null;
            var who = mine ? "You" : ChatDeviceLabel(m.From, GroupRules.Find(g, m.From)?.Name ?? "A device that left the group");
            var runKey = mine ? "me" : who; var firstOfRun = runKey != lastRun; lastRun = runKey;
            if (m.View != 0) { ChatAddRun(list, ChatGroupViewBubble(g, m, who, ChatTime(at) + (mine && GroupStatus(g, m) is { Length: > 0 } gs1 ? "  •  " + gs1 : ""), again, why, render, mine ? ChatGroupTick(m) : null), runKey); continue; }   // one-view: the text is never drawn in the list
            ChatAddRun(list, ChatBubble(firstOfRun ? who : null, m.Text, ChatTime(at) + (mine && GroupStatus(g, m) is { Length: > 0 } gs2 ? "  •  " + gs2 : "") + GroupDeletes(m), mine, again, why, ChatSearch.GroupRef(m.From, m.Id) == focusRef, hl, mine ? ChatGroupTick(m) : null), runKey);
        }
        return list;
    }

    void AddGroupConversation(StackPanel card, ChatGroup g, Action render)
    {
        var key = "g:" + g.Id; var me = ChatId.DeviceId();
        var gks = ChatGroupKeys.Status(g);
        card.Children.Add(new TextBlock { Text = "Messages go to the owner of the group, which forwards them to the others, so the owner's device must be on with chat open (or receiving in the background). Each message is signed by its sender, so the owner cannot change it or write one in another device's name. " + gks.Text + " The owner's device passes the messages on and, as a member of the group, can read them; a device that is not in the group cannot. " + ChatSavedText(), Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        card.Children.Add(ChatSearchToggle(key, render));
        card.Children.Add(ChatGroupMessageList(g, render));

        var send = new Button { Content = "Send", Style = ChatRes("MiPrimaryButton") };
        var (box, hint) = ChatComposer("Write a message to the group", key, send, gks.Ready);   // no group key: nothing can be sent, and the text above says why
        send.Click += async (_, _) =>
        {
            var t = ChatNewlines(box.Text);
            if (string.IsNullOrWhiteSpace(t)) return;
            chatDraft[key] = ""; box.Text = "";
            var (stored, err) = await ChatEngine.SendGroupMessage(g.Id, t);
            if (err == null) return;
            if (!stored) { chatDraft[key] = t; box.Text = t; await Msg("Message not sent", err + "\n\nYour text is back in the box."); }   // nothing was stored: the text is not lost
            else await Msg("Not delivered to everybody yet", err + "\n\nIt is sent again by itself while chat is open (up to 24 hours), or use \"Send again\".");
        };
        card.Children.Add(box); card.Children.Add(hint); card.Children.Add(send);
        var cur = GroupTtl.Effective(g.TtlMask, ChatGroupStore.Timer(g.Id));
        card.Children.Add(ChatFileButton("Disappearing messages", async () =>
        {
            var idx = Enumerable.Range(0, GroupTtl.Options.Length).Where(i => i > 0 && GroupTtl.Allowed(g.TtlMask, GroupTtl.Options[i])).ToList();
            var pick = await PickChatTime("New messages disappear after everybody has them", idx.Select(i => GroupTtl.Labels[i]).ToArray(), Math.Max(0, idx.FindIndex(i => GroupTtl.Options[i] == cur)));
            if (pick >= 0) { ChatGroupStore.SetTimer(g.Id, GroupTtl.Options[idx[pick]]); render(); }
        }));
        card.Children.Add(new TextBlock { Text = "New messages: " + (cur == 0 ? "do not disappear" : "disappear " + GroupTtl.Labels[Array.IndexOf(GroupTtl.Options, cur)].ToLowerInvariant() + " after everybody has them") + ". The group allows: " + GroupTimerText(g) + " Each device erases its own copy; a device that runs an older Move It is not sent a message that would disappear, and a copy somebody saved or photographed elsewhere is out of Move It's control.", Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        card.Children.Add(ChatFileButton("Send as one-view", async () =>
        {
            var t = ChatNewlines(box.Text);
            if (string.IsNullOrWhiteSpace(t)) { await Msg("One-view message", "Write the message first, then choose Send as one-view."); return; }
            chatDraft[key] = ""; box.Text = "";
            var (stored, err) = await ChatEngine.SendGroupOneView(g.Id, t);
            if (err == null) return;
            if (!stored) { chatDraft[key] = t; box.Text = t; await Msg("One-view message not sent", err + "\n\nYour text is back in the box."); }   // nothing was stored: the text is not lost
            else await Msg("Not delivered to everybody yet", err + "\n\nIt is sent again by itself while chat is open (up to 24 hours), or use \"Send again\".");
        }));
        card.Children.Add(new TextBlock { Text = "One-view: each member can open it once, then the text is erased on that device (an unopened one is erased after 7 days). It is sent only to devices that run a version that supports it, and you are not told who opened it. Move It blocks screenshots of its window while it is open where Windows allows it, but it cannot stop someone from photographing the screen or copying what they read.", Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
    }
}

// the state of one search box (Phase 5B): the typed text, the last result and the running search. Memory only.
sealed class ChatSearchState
{
    public string Query = "";
    public ChatSearchResult? Result;
    public bool Busy, Failed;
    public CancellationTokenSource? Cts;
    public Action? Refresh;   // draws the result into the box that is on the page now (a redraw makes a new box)
}
