using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace MoveIt;

// Local Chat, new look (Phase 1 of the redesign): a WhatsApp-style conversation. Move It's own colours, WhatsApp's layout:
//   header (avatar, name, status, search, menu)  >  messages (round bubbles, day chips, ticks)  >  one rounded composer bar with a paperclip menu.
// Everything that used to be a row of buttons under the text box (Nickname, Safety number, Disappearing messages, Remote access, Set address, ...) is in the
// contact-info panel that opens when the header is clicked. Nothing here changes how messages are sent, stored, encrypted or verified: it calls the same ChatEngine functions as before.
//
// Colours: the old code read brushes such as CardBackgroundFillColorDefaultBrush from Application.Current.Resources. That follows the WINDOWS theme, not the theme chosen in Move It's
// settings, so a dark Move It on a light Windows showed a light grey slab. The palette below is explicit and follows RootGrid.ActualTheme (UpdateChatTheme).
public sealed partial class MainWindow
{
    static bool chatDarkFlag = true;
    readonly HashSet<string> chatInfoOpen = new();            // conversations whose contact-info panel is open
    readonly Dictionary<string, double> chatFromBottom = new(); // conversation -> how far the list is scrolled up from the newest message (0 = at the bottom)

    void UpdateChatTheme() { try { chatDarkFlag = RootGrid.ActualTheme != ElementTheme.Light; } catch { chatDarkFlag = true; } }

    // ---- palette ----
    static SolidColorBrush ChatRgb(string hex)
    {
        var h = hex.TrimStart('#');
        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, Convert.ToByte(h.Substring(0, 2), 16), Convert.ToByte(h.Substring(2, 2), 16), Convert.ToByte(h.Substring(4, 2), 16)));
    }
    static Brush ChatPPane => ChatRgb(chatDarkFlag ? "#0F1111" : "#EFEAE2");     // behind the messages
    static Brush ChatPBar => ChatRgb(chatDarkFlag ? "#161717" : "#FFFFFF");      // header, composer, side list, panels
    static Brush ChatPOther => ChatRgb(chatDarkFlag ? "#242626" : "#FFFFFF");    // a received bubble
    static Brush ChatPMine => ChatRgb(chatDarkFlag ? "#144D37" : "#D9FDD3");  // a sent bubble
    static Brush ChatPInput => ChatRgb(chatDarkFlag ? "#242626" : "#F0F2F5");    // the text box
    static Brush ChatPChip => ChatRgb(chatDarkFlag ? "#242626" : "#FFFFFF");     // day chips, the encryption note
    static Brush ChatPSel => ChatRgb(chatDarkFlag ? "#2E2F2F" : "#F0F2F5");      // the selected row in the list
    static Brush ChatPLine => ChatRgb(chatDarkFlag ? "#2A2C2C" : "#E9EDEF");
    static Brush ChatPAccent => ChatRgb(chatDarkFlag ? "#21C063" : "#00A884");
    static Brush ChatPSub => ChatRgb(chatDarkFlag ? "#9FA1A1" : "#54656F");      // small grey text
    static Brush ChatPWhite => new SolidColorBrush(Microsoft.UI.Colors.White);
    static Brush ChatPClear => new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    static Brush ChatBubbleBrush(bool mine) => mine ? ChatPMine : ChatPOther;
    static CornerRadius ChatBubbleCorners(bool mine) => mine ? new CornerRadius(18, 18, 6, 18) : new CornerRadius(18, 18, 18, 6);
    /// the sent bubble is a deep green in dark and a pale green in light, so its text simply follows the theme
    static ElementTheme ChatBubbleTheme(bool mine) => ElementTheme.Default;

    // ---- avatars ----
    static readonly string[] ChatHues = { "#2E9BD6", "#E0668A", "#0FAE86", "#D9A441", "#7C8CF0", "#EE7F5C", "#CC6FB8", "#8E6B3E" };

    static Brush ChatHue(string name)
    {
        uint h = 7;
        foreach (var c in name ?? "") h = unchecked(h * 31 + c);
        return ChatRgb(ChatHues[h % (uint)ChatHues.Length]);
    }

    /// the device icon for a paired device (Phase 6a): laptop for Windows, phone for Android. No initials. [kind] "tablet" / "phone" / "laptop" overrides it once a device tells its kind (Phase 6b).
    static string ChatDeviceGlyph(string? platform, string? kind = null) => kind switch
    {
        "tablet" => "\uE70A", "phone" => "\uE8EA", "laptop" => "\uE7F8",
        _ => platform == "android" ? "\uE8EA" : "\uE7F8"
    };

    static readonly Dictionary<string, Microsoft.UI.Xaml.Media.Imaging.BitmapImage> chatPhotoCache = new();

    /// a brush that paints a profile photo (base64 JPEG); [key] names this picture version so it is decoded once. null = it cannot be shown.
    static ImageBrush? ChatPhotoBrush(string key, string b64)
    {
        try
        {
            if (b64.Length == 0) return null;
            if (!chatPhotoCache.TryGetValue(key, out var bmp))
            {
                if (chatPhotoCache.Count > 64) chatPhotoCache.Clear();
                bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                bmp.SetSource(new MemoryStream(Convert.FromBase64String(b64)).AsRandomAccessStream());
                chatPhotoCache[key] = bmp;
            }
            return new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
        }
        catch { return null; }
    }

    /// a round picture: the photo the device sent (or, with [own], our own photo); without one a device icon (a people icon for a group). online = a small green dot (null = no dot). [name] only picks the colour.
    static FrameworkElement ChatAvatar(string name, double size, bool group = false, bool? online = null, string? platform = null, string? peerId = null, bool own = false)
    {
        var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        ImageBrush? photo = null;
        string kind = "";
        if (own) { var o = ChatProfiles.Own(); photo = ChatPhotoBrush("own:" + o.Ver, o.Photo); kind = ChatProfiles.OwnKind; }
        else if (!group && peerId != null && ChatProfiles.Peer(peerId) is { } pp) { photo = ChatPhotoBrush(peerId + ":" + pp.Ver, pp.Photo); kind = pp.Kind; }
        if (photo != null) g.Children.Add(new Ellipse { Width = size, Height = size, Fill = photo });
        else
        {
            g.Children.Add(new Ellipse { Width = size, Height = size, Fill = ChatHue(name) });
            g.Children.Add(new FontIcon { Glyph = group ? "\uE716" : ChatDeviceGlyph(own ? "windows" : platform, kind), FontSize = size * 0.46, Foreground = ChatPWhite, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        if (online == true)
            g.Children.Add(new Ellipse { Width = size * 0.27, Height = size * 0.27, Fill = ChatRgb(chatDarkFlag ? "#21C063" : "#00A884"), Stroke = ChatPBar, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom });
        AutomationProperties.SetAccessibilityView(g, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return g;
    }

    static string ChatShortPresence(string peer) => (ChatEngine.IsOnline(peer) ? "Online  •  encrypted" : "Offline") + (ChatRemote.Allows(peer) ? "  •  " + ChatRemote.CountdownText() : "");

    static string ChatTimerLabel(long s) => s switch
    {
        0 => "Off", 30 => "30 seconds", 60 => "1 minute", 300 => "5 minutes", 3600 => "1 hour", 86400 => "24 hours", 604800 => "7 days",
        _ => s < 60 ? s + " seconds" : s < 3600 ? s / 60 + " minutes" : s < 86400 ? s / 3600 + " hours" : s / 86400 + " days"
    };

    Button ChatIconButton(string glyph, string tip, Action click, double size = 40)
    {
        var b = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Width = size, Height = size, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2), Background = ChatPClear, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(b, tip);
        AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// one line of the contact-info panel: icon, text, optional grey second line
    Button ChatInfoRow(string glyph, string text, string? sub, Func<Task> act, bool danger = false)
    {
        var content = new Grid { ColumnSpacing = 14 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new FontIcon { Glyph = glyph, FontSize = 17, Foreground = danger ? ChatRgb("#EF4444") : ChatPSub, VerticalAlignment = VerticalAlignment.Center, Width = 22 };
        var tx = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (danger) label.Foreground = ChatRgb("#EF4444");
        tx.Children.Add(label);
        if (!string.IsNullOrEmpty(sub)) tx.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(icon, 0); Grid.SetColumn(tx, 1);
        content.Children.Add(icon); content.Children.Add(tx);
        var b = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10, 12, 10),
            Background = ChatPClear, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(10)
        };
        AutomationProperties.SetName(b, text + (string.IsNullOrEmpty(sub) ? "" : ", " + sub));
        b.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("Chat", Plain.Why(ex)); } };
        return b;
    }

    readonly HashSet<string> chatAdvancedOpen = new();   // conversations whose Advanced section is open

    /// a section that is closed until its row is pressed (Phase 5: Advanced). [rows] are indented under it.
    FrameworkElement ChatAdvancedSection(string key, string title, string sub, params FrameworkElement[] rows)
    {
        var inner = new StackPanel { Spacing = 2, Margin = new Thickness(22, 0, 0, 0), Visibility = chatAdvancedOpen.Contains(key) ? Visibility.Visible : Visibility.Collapsed };
        foreach (var r in rows) inner.Children.Add(r);
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 12, Foreground = ChatPSub, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5), RenderTransform = new RotateTransform { Angle = inner.Visibility == Visibility.Visible ? 90 : 0 } };
        Button? head = null;
        head = ChatInfoRow("\uE713", title, sub, () =>
        {
            var open = inner.Visibility != Visibility.Visible;
            inner.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            ((RotateTransform)chevron.RenderTransform).Angle = open ? 90 : 0;
            if (open) chatAdvancedOpen.Add(key); else chatAdvancedOpen.Remove(key);
            AutomationProperties.SetName(head!, title + ", " + (open ? "open" : "closed"));
            return Task.CompletedTask;
        });
        var g = (Grid)head.Content;
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(chevron, 2); g.Children.Add(chevron);
        AutomationProperties.SetName(head, title + ", " + (inner.Visibility == Visibility.Visible ? "open" : "closed"));
        var box = new StackPanel { Spacing = 2 };
        box.Children.Add(head); box.Children.Add(inner);
        return box;
    }

    // ---- the files part of the attach menu (the same actions the old buttons had) ----
    async Task ChatPickAndSendFiles(string peer)
    {
        var p = Init(new FileOpenPicker()); p.FileTypeFilter.Add("*");
        var files = await p.PickMultipleFilesAsync();
        if (files == null || files.Count == 0) return;
        await OfferChatFiles(peer, files.Select(f => f.Path));
    }

    async Task ChatPickAndSendFolder(string peer)
    {
        var p = Init(new FolderPicker()); p.FileTypeFilter.Add("*");
        if (await p.PickSingleFolderAsync() is { } folder) await OfferChatFiles(peer, new[] { folder.Path });
    }

    async Task ChatPickOneViewPicture(string peer)
    {
        var p = Init(new FileOpenPicker());
        foreach (var e in new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" }) p.FileTypeFilter.Add(e);
        if (await p.PickSingleFileAsync() is not { } pic) return;
        if (!await AskChatHostTime()) return;
        if (await ChatEngine.OfferOneViewImage(peer, pic.Path) is { } err) await Msg("Picture not sent", err);
    }

    async Task ChatPickHostingTime()
    {
        var i = await PickChatTime("When I send files", ChatHostTimes.Prepend("Ask every time").ToArray(), ChatHostDefault() + 1);
        if (i >= 0) File.WriteAllText(ChatHostFile, (i - 1).ToString());
    }

    /// the file transfers of one device (offered, receiving, done): drawn inside the message list, like the messages
    StackPanel ChatFilesList(ChatDevice d)
    {
        var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        chatFilePanels[d.Id] = list;
        DrawChatFiles(d.Id);
        return list;
    }

    /// files and folders dropped on the conversation are offered to the device
    void ChatEnableDrop(UIElement el, string peer)
    {
        el.AllowDrop = true;
        el.DragOver += (_, e) => { if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy; };
        el.Drop += async (_, e) => { try { await OfferChatItems(peer, e.DataView); } catch (Exception ex) { await Msg("File not sent", Plain.Why(ex)); } };
    }

    // ---- the composer bar ----
    /// attach item = (icon glyph, label, colour, action). onSend / onOneView get the text and a function that puts the text back into the box when nothing was stored.
    FrameworkElement ChatComposerBar(string draftKey, string placeholder, bool allowed, Func<string, Action<string>, Task> onSend, Func<string, Action<string>, Task> onOneView,
        List<(string Glyph, string Label, string Color, Func<Task> Act)> attach, Action? beforeSend = null, string? pastePeer = null)
    {
        var box = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 44, MaxHeight = 140, FontSize = 14.5, PlaceholderText = placeholder, VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 11, 6, 9), Text = chatDraft.TryGetValue(draftKey, out var dr) ? dr : ""
        };
        // flat text box: no frame, no coloured line when it has the focus (the rounded bar around it is the frame)
        foreach (var k in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled" })
            box.Resources[k] = ChatPClear;
        box.Resources["TextControlBorderThemeThickness"] = new Thickness(0);
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        box.BorderThickness = new Thickness(0);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Hidden);
        AutomationProperties.SetName(box, placeholder);

        var send = new Button { Style = ChatRes("MiPrimaryButton"), Background = ChatPAccent, Foreground = ChatPWhite, Width = 44, Height = 44, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(22), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) };
        send.Content = new FontIcon { Glyph = "\uE724", FontSize = 16 };
        ToolTipService.SetToolTip(send, "Send (Enter)");
        AutomationProperties.SetName(send, "Send");

        var hint = new TextBlock { FontSize = 12, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18, 0, 18, 4), Visibility = Visibility.Collapsed };
        void Update()
        {
            chatDraft[draftKey] = box.Text;
            var n = box.Text.Length; var over = n > ChatEngine.MaxText;
            send.IsEnabled = allowed && !over && box.Text.Trim().Length > 0;
            if (over) { hint.Text = "This message is " + (n - ChatEngine.MaxText).ToString("N0") + " characters too long (limit " + ChatEngine.MaxText.ToString("N0") + "). Shorten it to send it."; hint.Visibility = Visibility.Visible; }
            else if (n > ChatEngine.MaxText * 8 / 10) { hint.Text = n.ToString("N0") + " of " + ChatEngine.MaxText.ToString("N0") + " characters."; hint.Visibility = Visibility.Visible; }
            else hint.Visibility = Visibility.Collapsed;
        }
        void Restore(string t) { chatDraft[draftKey] = t; box.Text = t; }
        chatPasteBox = box; chatPastePeer = pastePeer;   // Ctrl+V of files or a picture (a group chat has no file sending: null)
        box.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.V || pastePeer == null) return;
            if (!Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            try
            {
                var view = Clipboard.GetContent();
                if (view.Contains(StandardDataFormats.Text) || !(view.Contains(StandardDataFormats.StorageItems) || view.Contains(StandardDataFormats.Bitmap))) return;
                e.Handled = true;
                await ChatPasteAsync(pastePeer, view);
            }
            catch (Exception ex) { await Msg("Could not paste", Plain.Why(ex)); }
        };
        box.TextChanged += (_, _) => Update();

        // Enter sends, Shift+Enter starts a new line. While an input method (Hindi, Chinese, ...) is still composing a word, or has just finished one, Enter belongs to it: nothing is sent.
        bool composing = false; long composedAt = 0;
        box.TextCompositionStarted += (_, _) => composing = true;
        box.TextCompositionEnded += (_, _) => { composing = false; composedAt = Environment.TickCount64; };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            if (composing) return;
            if (Environment.TickCount64 - composedAt < 250) { e.Handled = true; return; }
            var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (shift) return;
            e.Handled = true;
            if (send.IsEnabled) new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(send).Invoke();
        };
        send.Click += async (_, _) =>
        {
            var t = ChatNewlines(box.Text);
            if (string.IsNullOrWhiteSpace(t)) return;
            beforeSend?.Invoke();
            chatDraft[draftKey] = ""; box.Text = "";
            await onSend(t, Restore);
        };

        // right-click (or touch and hold) on Send: send as one-view
        var sendMenu = new MiMenu();
        var ov = new MenuFlyoutItem { Text = "Send as one-view message" };
        ov.Click += async (_, _) => await RunOneView();
        sendMenu.Items.Add(ov);
        send.ContextFlyout = sendMenu;
        async Task RunOneView()
        {
            var t = ChatNewlines(box.Text);
            if (string.IsNullOrWhiteSpace(t)) { await Msg("One-view message", "Write the message first, then choose one-view."); return; }
            beforeSend?.Invoke();
            chatDraft[draftKey] = ""; box.Text = "";
            await onOneView(t, Restore);
        }

        // the paperclip: a small pop-up with round icon tiles
        var items = new List<(string Glyph, string Label, string Color, Func<Task> Act)>(attach);
        Func<Task> ovAct = RunOneView;
        items.Add(("\uE8BD", "One-view message", "#E5484D", ovAct));
        var attachBtn = ChatIconButton("\uE723", "Attach", () => { }, 42);
        attachBtn.VerticalAlignment = VerticalAlignment.Bottom;
        var fly = new Flyout { Placement = FlyoutPlacementMode.TopEdgeAlignedLeft };
        // a short vertical list: a round coloured icon, then the word (the same layout the other chat apps use for their attach card)
        var tiles = new StackPanel { Spacing = 2, MinWidth = 230 };
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var circle = new Grid { Width = 38, Height = 38, VerticalAlignment = VerticalAlignment.Center };
            circle.Children.Add(new Ellipse { Width = 38, Height = 38, Fill = ChatRgb(it.Color) });
            circle.Children.Add(new FontIcon { Glyph = it.Glyph, FontSize = 17, Foreground = ChatPWhite, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            var line = new Grid { ColumnSpacing = 14 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock { Text = it.Label, FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(circle, 0); Grid.SetColumn(label, 1);
            line.Children.Add(circle); line.Children.Add(label);
            var tile = new Button { Content = line, Background = ChatPClear, BorderThickness = new Thickness(0), Padding = new Thickness(10, 7, 14, 7), CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(tile, it.Label);
            var act = it.Act;
            tile.Click += async (_, _) =>
            {
                fly.Hide();
                try { await act(); } catch (Exception ex) { await Msg("Attach", Plain.Why(ex)); }
            };
            tiles.Children.Add(tile);
        }
        fly.Content = tiles;
        attachBtn.Flyout = fly;

        var bar = new Grid { ColumnSpacing = 6 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var inputFrame = new Border { Background = ChatPInput, MinHeight = 46, CornerRadius = new CornerRadius(30), Padding = new Thickness(6, 0, 14, 0), Child = box, VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetColumn(attachBtn, 0); Grid.SetColumn(inputFrame, 1); Grid.SetColumn(send, 2);
        bar.Children.Add(attachBtn); bar.Children.Add(inputFrame); bar.Children.Add(send);

        var host = new StackPanel { Spacing = 0, Background = ChatPBar, Padding = new Thickness(10, 8, 10, 8) };
        host.Children.Add(hint); host.Children.Add(bar);
        Update();
        return host;
    }

    // ---- the whole conversation ----
    /// null = this conversation is gone (removed device, deleted or locked group)
    FrameworkElement? BuildChatConversationView(string key, Action render)
    {
        UpdateChatTheme();
        if (key.StartsWith("g:"))
        {
            var g = ChatGroups.All().FirstOrDefault(x => "g:" + x.Id == key);
            if (g == null || !ChatGroups.Intact(g)) return null;
            var view = BuildGroupConversationView(key, g, render);
            ChatReadMarks.MarkRead(key, ChatGroupStore.History(g.Id) is { Count: > 0 } gh ? gh[^1].Id : null);
            return view;
        }
        var d = ChatDevices.All().FirstOrDefault(x => x.Id == key && x.Approved);
        if (d == null) return null;
        var v = BuildDeviceConversationView(key, d, render);
        ChatReadMarks.MarkRead(key, ChatStore.History(d.Id) is { Count: > 0 } dh ? dh[^1].Id : null);   // what is on screen now counts as read
        return v;
    }

    FrameworkElement BuildDeviceConversationView(string key, ChatDevice d, Action render)
    {
        var title = ChatProfiles.NameOf(d);
        var status = new TextBlock { Text = ChatShortPresence(d.Id), Tag = "short", FontSize = 12, Foreground = ChatPSub, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);   // a screen reader says when the device connects or goes away
        chatPresenceLabels[d.Id] = status;
        chatModeRefresh["status:" + d.Id] = () => status.Text = ChatShortPresence(d.Id);   // the countdown ("Global on · 58 min left") counts down while the chat stays open

        var messages = new StackPanel { Spacing = 0, Margin = new Thickness(16, 8, 16, 10) };
        messages.Children.Add(ChatEncryptionChip(() => new List<ChatInfoSection>
        {
            new("\uE72E", "Private between the two devices", "Messages are sent only over an encrypted connection to this device.\nIts identity is checked first and every connection uses new keys.\nIf no safe connection can be made, nothing is sent."),
            new("\uE74E", "Saved on this laptop", ChatSavedText()),
            new("\uE77B", "Is this the right device?", ChatSecurityText(d)),
            new("\uE7B3", "One-view messages", "The other person can open one once, then the text is erased on both devices (an unopened one is erased after 7 days).\nIt works only while the other device is connected and up to date.\nMove It blocks screenshots of its window where Windows allows it, but it cannot stop someone photographing the screen or copying what they read.")
        }));
        var list = ChatDeviceMessageList(d, render);
        list.Margin = new Thickness(0);
        messages.Children.Add(list);
        messages.Children.Add(ChatFilesList(d));

        var composer = ChatComposerBar(d.Id, "Type a message", true,
            async (t, restore) =>
            {
                var err = await ChatEngine.SendText(d.Id, t);
                if (err != null) await Msg("Message not sent", err + "\n\nIt stays in the list: use Retry.");
            },
            async (t, restore) =>
            {
                var (stored, err) = await ChatEngine.SendOneView(d.Id, t);
                if (err == null) return;
                if (!stored) { restore(t); await Msg("One-view message not sent", err + "\n\nYour text is back in the box."); }   // nothing was stored: the text is not lost
                else await Msg("Message not sent", err + "\n\nIt stays in the list: use Retry.");
            },
            new List<(string, string, string, Func<Task>)>
            {
                ("\uE8A5", "Files", "#B84FD8", () => ChatPickAndSendFiles(d.Id)),
                ("\uE8B7", "Folder", "#E8A33A", () => ChatPickAndSendFolder(d.Id)),
                ("\uE77F", "Copied files", "#1BA9C9", () => OfferChatItems(d.Id, Clipboard.GetContent())),
                ("\uE91B", "One-view picture", "#1FA855", () => ChatPickOneViewPicture(d.Id))
            },
            () => chatFromBottom[key] = 0, d.Id);

        Task SetAddress() => ChatSetAddress(d, render);
        Task Nick() => ChatNick(d, render);
        Task Safety() => ChatSafetyNumber(d, render);
        Task Disappear() => ChatDisappearDevice(d, render);
        Task Mute() { ChatStore.SetMuted(d.Id, !ChatStore.Muted(d.Id)); render(); return Task.CompletedTask; }
        Task Remove() => ChatRemoveDevice(d, render);
        async Task Clear()
        {
            if (!await Confirm("Clear this chat?", $"All messages with \"{title}\" are erased from this laptop, including messages that were not sent yet.\n\nNot deleted: \"{title}\" keeps its own copy, and files you already saved stay.", "Clear chat", "Cancel")) return;
            ChatStore.Clear(d.Id); ChatForgetFiles(d.Id); render(); ChatSideSoon();
        }

        FrameworkElement Info()
        {
            var ips = ChatPeers.Ips(d.Id);
            var p = new StackPanel { Spacing = 2 };
            p.Children.Add(ChatInfoHead(title, (d.Platform == "android" ? "Android" : "Windows") + (ips.Count > 0 ? "  •  " + string.Join(", ", ips) : "  •  address not known yet"), false, ChatEngine.IsOnline(d.Id), d.Platform, d.Id));
            var muted = ChatStore.Muted(d.Id);
            p.Children.Add(ChatInfoRow("\uE70F", "Nickname", d.Nickname.Length > 0 ? d.Nickname + " (only you see it)" : "Only you see it.", Nick));
            p.Children.Add(ChatInfoRow("\uE721", "Search in this chat", null, () => { ChatToggleSearch(key, render); return Task.CompletedTask; }));
            p.Children.Add(ChatInfoRow(muted ? "\uE7ED" : "\uE7EE", muted ? "Unmute notifications" : "Mute notifications", muted ? "Notifications for this device are off." : "No notification for new messages from this device.", Mute));
            p.Children.Add(ChatInfoRow("\uE823", "Disappearing messages", ChatTimerLabel(ChatStore.Timer(d.Id)), Disappear));
            p.Children.Add(ChatInfoRow("\uE72E", "Verify this device", SafetyLine(d), Safety));
            p.Children.Add(ChatInfoRow("\uE894", "Clear chat", "Erases the messages on this laptop only.", Clear));
            p.Children.Add(ChatAdvancedSection(key, "Advanced", "Address, remote access and hosting time",
                ChatInfoRow("\uE707", "Set address", ips.Count > 0 ? ips[0] : "Not known yet. Type the other device's IP address when it is not found by itself.", SetAddress),
                ChatInfoRow("\uE774", "Remote access", "Chat with this device over the internet, only while you allow it.", () => ChatRemoteDialog(d)),
                ChatInfoRow("\uE896", "Default hosting time", "How long this laptop keeps receiving after you send a file.", ChatPickHostingTime)));
            p.Children.Add(ChatInfoRow("\uE74D", "Remove device", "Deletes the pairing and this chat from this laptop. It asks first.", Remove, true));
            p.Children.Add(new TextBlock { Text = ChatSecurityText(d), FontSize = 12, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 14, 12, 6) });
            return p;
        }
        static string SafetyLine(ChatDevice dd) { try { return ChatSafety.IsVerified(dd) ? "Verified: you compared the numbers." : "Not verified yet. Compare a number with the other device to be sure nobody sat between you."; } catch { return ""; } }

        var more = new MiMenu();   // only what is used every day; the rest is in Contact info (Advanced)
        void AddMore(string text, string glyph, Func<Task> act, bool danger = false)
        {
            var mi = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            if (danger) mi.Foreground = ChatRgb("#EF4444");
            mi.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("Chat", Plain.Why(ex)); } };
            more.Items.Add(mi);
        }
        var mutedNow = ChatStore.Muted(d.Id);
        AddMore("Contact info", "\uE77B", () => { ChatToggleInfo(key, render); return Task.CompletedTask; });
        AddMore("Search", "\uE721", () => { ChatToggleSearch(key, render); return Task.CompletedTask; });
        AddMore(mutedNow ? "Unmute notifications" : "Mute notifications", mutedNow ? "\uE7ED" : "\uE7EE", Mute);
        AddMore("Disappearing messages", "\uE823", Disappear);
        AddMore("Clear chat", "\uE894", Clear);
        AddMore("Remove device", "\uE74D", Remove, true);

        var frame = ChatConvFrame(key, title, false, true, ChatEngine.IsOnline(d.Id), status, messages, composer, Info, more, render, d.Platform);
        ChatEnableDrop(frame, d.Id);
        return frame;
    }

    FrameworkElement BuildGroupConversationView(string key, ChatGroup g, Action render)
    {
        var gks = ChatGroupKeys.Status(g);
        var status = new TextBlock { Text = "Group  •  " + g.Members.Count + (g.Members.Count == 1 ? " device" : " devices"), FontSize = 12, Foreground = ChatPSub, TextTrimming = TextTrimming.CharacterEllipsis };

        var messages = new StackPanel { Spacing = 0, Margin = new Thickness(16, 8, 16, 10) };
        messages.Children.Add(ChatEncryptionChip(() => new List<ChatInfoSection>
        {
            new("\uE716", "Through the group owner", "Messages go to the owner of the group, which forwards them to the others.\nSo the owner's device must be on with chat open (or receiving in the background)."),
            new("\uE72E", "Signed and encrypted", "Each message is signed by its sender and sent over an encrypted connection."),
            new("\uE7B3", "One-view messages", "Each member can open one once, then the text is erased on that device (an unopened one is erased after 7 days).\nIt is sent only to devices that support it, and you are not told who opened it.\nMove It blocks screenshots of its window where Windows allows it, but it cannot stop someone photographing the screen or copying what they read.")
        }));
        var list = ChatGroupMessageList(g, render);
        list.Margin = new Thickness(0);
        messages.Children.Add(list);

        var composer = ChatComposerBar(key, "Type a message to the group", gks.Ready,   // no group key: nothing can be sent
            async (t, restore) =>
            {
                var (stored, err) = await ChatEngine.SendGroupMessage(g.Id, t);
                if (err == null) return;
                if (!stored) { restore(t); await Msg("Message not sent", err + "\n\nYour text is back in the box."); }
                else await Msg("Not delivered to everybody yet", err + "\n\nIt is sent again by itself while chat is open (up to 24 hours), or use \"Send again\".");
            },
            async (t, restore) =>
            {
                var (stored, err) = await ChatEngine.SendGroupOneView(g.Id, t);
                if (err == null) return;
                if (!stored) { restore(t); await Msg("One-view message not sent", err + "\n\nYour text is back in the box."); }
                else await Msg("Not delivered to everybody yet", err + "\n\nIt is sent again by itself while chat is open (up to 24 hours), or use \"Send again\".");
            },
            new List<(string, string, string, Func<Task>)>(),
            () => chatFromBottom[key] = 0);

        Task Disappear() => ChatDisappearGroup(g, render);
        FrameworkElement Info()
        {
            var cur = GroupTtl.Effective(g.TtlMask, ChatGroupStore.Timer(g.Id));
            var p = new StackPanel { Spacing = 2 };
            p.Children.Add(ChatInfoHead(g.Name, "Group  •  " + g.Members.Count + (g.Members.Count == 1 ? " device" : " devices") + "  •  Key version " + g.Epoch, true, false));
            p.Children.Add(ChatInfoRow("\uE713", "Group settings", "Members, keys, rules", () => { openChatGroup = g.Id; ChatSelect(null); return Task.CompletedTask; }));
            p.Children.Add(ChatInfoRow("\uE823", "Disappearing messages", cur == 0 ? "Off" : ChatTimerLabel(cur), Disappear));
            p.Children.Add(ChatInfoRow("\uE721", "Search in this chat", null, () => { ChatToggleSearch(key, render); return Task.CompletedTask; }));
            return p;
        }

        var more = new MiMenu();
        void AddMore(string text, Func<Task> act) { var mi = new MenuFlyoutItem { Text = text }; mi.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("Chat", Plain.Why(ex)); } }; more.Items.Add(mi); }
        AddMore("Group info", () => { ChatToggleInfo(key, render); return Task.CompletedTask; });
        AddMore("Search in chat", () => { ChatToggleSearch(key, render); return Task.CompletedTask; });
        AddMore("Disappearing messages", Disappear);

        return ChatConvFrame(key, g.Name, true, false, false, status, messages, composer, Info, more, render);
    }

    // ---- actions that used to be buttons ----
    async Task ChatSetAddress(ChatDevice d, Action render)
    {
        var ips = ChatPeers.Ips(d.Id);
        var ip = await AskChatText("Address of this device", ips.Count > 0 ? ips[0] : "", "192.168.1.20");
        if (string.IsNullOrWhiteSpace(ip)) return;
        try { ChatPeers.Set(d.Id, ip); } catch (Exception ex) { await Msg("Not saved", Plain.Why(ex)); }
        render();
    }

    async Task ChatNick(ChatDevice d, Action render) { await RenameChatDevice(d); render(); }

    async Task ChatSafetyNumber(ChatDevice d, Action render) { await ShowChatSafetyFromWorkspace(d); render(); }

    async Task ChatDisappearDevice(ChatDevice d, Action render)
    {
        long[] secs = { 30, 60, 300, 3600, 86400, 604800 };
        var i = await PickChatTime("New messages disappear after delivery", new[] { "30 seconds", "1 minute", "5 minutes", "1 hour", "24 hours", "7 days" }, Math.Max(0, Array.IndexOf(secs, ChatStore.Timer(d.Id))));
        if (i >= 0) { ChatStore.SetTimer(d.Id, secs[i]); render(); }
    }

    async Task ChatDisappearGroup(ChatGroup g, Action render)
    {
        var cur = GroupTtl.Effective(g.TtlMask, ChatGroupStore.Timer(g.Id));
        var idx = Enumerable.Range(0, GroupTtl.Options.Length).Where(i => i > 0 && GroupTtl.Allowed(g.TtlMask, GroupTtl.Options[i])).ToList();
        var pick = await PickChatTime("New messages disappear after everybody has them", idx.Select(i => GroupTtl.Labels[i]).ToArray(), Math.Max(0, idx.FindIndex(i => GroupTtl.Options[i] == cur)));
        if (pick >= 0) { ChatGroupStore.SetTimer(g.Id, GroupTtl.Options[idx[pick]]); render(); }
    }

    void ChatToggleInfo(string key, Action render)
    {
        if (!chatInfoOpen.Remove(key)) chatInfoOpen.Add(key);
        render();
    }

    void ChatToggleSearch(string key, Action render)
    {
        if (chatSearchOpen.Contains(key))
        {
            chatSearchOpen.Remove(key);
            if (chatSearches.Remove(key, out var old)) { try { old.Cts?.Cancel(); } catch { } }   // closing drops the results
        }
        else chatSearchOpen.Add(key);
        render();
    }

    /// the centred "messages are encrypted" note; clicking it shows the full explanation that used to fill the top of the page
    UIElement ChatEncryptionChip(Func<List<ChatInfoSection>> sections)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        line.Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(new TextBlock { Text = "Messages are end-to-end encrypted. Click for details.", FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        var chip = new Button
        {
            Content = line,
            HorizontalAlignment = HorizontalAlignment.Center, Background = ChatPChip, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 2, 0, 8)
        };
        AutomationProperties.SetName(chip, "Messages are end-to-end encrypted. Open for details.");
        chip.Click += async (_, _) => await ChatInfoDialog("Encryption and privacy", sections());
        return chip;
    }

    FrameworkElement ChatInfoHead(string title, string sub, bool group, bool online, string? platform = null, string? peerId = null)
    {
        var p = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 14) };
        var av = ChatAvatar(title, 88, group, group ? null : online, platform, peerId); av.HorizontalAlignment = HorizontalAlignment.Center;
        p.Children.Add(av);
        p.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        p.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = ChatPSub, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        return p;
    }

    /// header, optional search strip, the scrolling messages, the composer, and the contact-info panel on top at the right
    FrameworkElement ChatConvFrame(string key, string title, bool group, bool isDevice, bool online, TextBlock status, StackPanel messages, FrameworkElement composer, Func<FrameworkElement> info, MenuFlyout more, Action render, string? platform = null, string? peerId = null)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // header
        var head = new Grid { ColumnSpacing = 4, Padding = new Thickness(12, 8, 8, 8), Background = ChatPBar };
        int o = chatWide ? 0 : 1;   // narrow window: the conversation replaces the list, so the header starts with a Back arrow
        if (o == 1) head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (isDevice) head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // the live link pill and the one-tap swap (Phase 11)
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var who = new Grid { ColumnSpacing = 12 };
        who.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        who.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var names = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        names.Children.Add(status);
        var av = ChatAvatar(title, 40, group, isDevice ? online : null, platform, isDevice ? key : null);
        Grid.SetColumn(av, 0); Grid.SetColumn(names, 1);
        who.Children.Add(av); who.Children.Add(names);
        var whoBtn = new Button { Content = who, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = ChatPClear, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 4, 2), CornerRadius = new CornerRadius(10) };
        AutomationProperties.SetName(whoBtn, title + ". Open contact info.");
        whoBtn.Click += (_, _) => ChatToggleInfo(key, render);
        var searchBtn = ChatIconButton("\uE721", "Search in chat", () => ChatToggleSearch(key, render));
        var moreBtn = ChatIconButton("\uE712", "More", () => { });
        moreBtn.Flyout = more;
        int pc = isDevice ? 1 : 0;
        Grid.SetColumn(whoBtn, o); Grid.SetColumn(searchBtn, o + 1 + pc); Grid.SetColumn(moreBtn, o + 2 + pc);
        head.Children.Add(whoBtn); head.Children.Add(searchBtn); head.Children.Add(moreBtn);
        if (isDevice) { var modeBar = ChatModeBar(key, render); Grid.SetColumn(modeBar, o + 1); head.Children.Add(modeBar); }
        if (o == 1)
        {
            var back = ChatIconButton("\uE72B", "Back to the chats", () => ChatSelect(null));
            Grid.SetColumn(back, 0); head.Children.Add(back);
        }
        FrameworkElement headChild = head;
        if (isDevice) { var headStack = new StackPanel { Spacing = 0 }; headStack.Children.Add(head); headStack.Children.Add(ChatLinkNotice(key, render)); headChild = headStack; }   // a line under the header only when something needs a word or a tap
        var headFrame = new Border { BorderBrush = ChatPLine, BorderThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(13, 13, 0, 0), Background = ChatPBar, Child = headChild };
        Grid.SetRow(headFrame, 0);
        grid.Children.Add(headFrame);

        // search strip (the same search box and results as before)
        if (chatSearchOpen.Contains(key))
        {
            var strip = new Border { Background = ChatPBar, Padding = new Thickness(14, 8, 14, 10), BorderBrush = ChatPLine, BorderThickness = new Thickness(0, 0, 0, 1), Child = BuildChatSearch(key, render) };
            Grid.SetRow(strip, 1);
            grid.Children.Add(strip);
        }

        // messages: stays where the person was reading; at the bottom it follows new messages
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = messages, Background = ChatPPane };
        bool ready = false; int fits = 0;
        void Fit()
        {
            var fromBottom = chatFromBottom.TryGetValue(key, out var v) ? v : 0;
            if (fromBottom < 0) { chatFromBottom.Remove(key); ready = true; return; }   // a message found by a search is brought into view by itself
            scroll.ChangeView(null, Math.Max(0, scroll.ScrollableHeight - fromBottom), null, true);
            ready = true;
        }
        messages.SizeChanged += (_, _) => { if (fits++ < 3) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Fit); };
        var (jumpHost, jumpUpdate) = ChatJumpButton(key, scroll);
        scroll.ViewChanged += (_, e) =>
        {
            if (ready && !e.IsIntermediate) chatFromBottom[key] = Math.Max(0, scroll.ScrollableHeight - scroll.VerticalOffset);
            if (ready) jumpUpdate();
        };
        scroll.SizeChanged += (_, _) => ChatApplyBubbleMax(messages, Math.Clamp(scroll.ActualWidth * 0.65, 220, 540));   // bubbles: at most 65 % of the pane
        var scrollHost = new Grid();
        scrollHost.Children.Add(scroll); scrollHost.Children.Add(jumpHost);
        Grid.SetRow(scrollHost, 2);
        grid.Children.Add(scrollHost);

        var line = new Border { BorderBrush = ChatPLine, BorderThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0, 0, 13, 13), Background = ChatPBar, Child = composer };
        Grid.SetRow(line, 3);
        grid.Children.Add(line);

        // contact info: on top of the messages, at the right
        if (chatInfoOpen.Contains(key))
        {
            var body = new StackPanel { Spacing = 0, Padding = new Thickness(10, 8, 10, 16) };
            var closeRow = new Grid();
            closeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            closeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var heading = new TextBlock { Text = group ? "Group info" : "Contact info", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            var close = ChatIconButton("\uE711", "Close", () => ChatToggleInfo(key, render), 36);
            Grid.SetColumn(heading, 0); Grid.SetColumn(close, 1);
            closeRow.Children.Add(heading); closeRow.Children.Add(close);
            body.Children.Add(closeRow);
            body.Children.Add(info());
            var panel = new Border
            {
                Width = 330, HorizontalAlignment = HorizontalAlignment.Right, Background = ChatPBar, BorderBrush = ChatPLine, BorderThickness = new Thickness(1, 0, 0, 0),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = body }
            };
            Grid.SetRow(panel, 1); Grid.SetRowSpan(panel, 3);
            grid.Children.Add(panel);
        }

        return new Border { Background = ChatPPane, CornerRadius = new CornerRadius(14), BorderBrush = ChatPLine, BorderThickness = new Thickness(1), Child = grid };
    }
}
