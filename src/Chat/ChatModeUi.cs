using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Local Chat and Global Chat, one place (Phase 11). The conversation header shows the LIVE link in one pill ("Local · Wi-Fi", "Global · via relay", "Connecting...", "Offline") and a one-tap swap button;
// the pill opens a small menu (Local / Global / Auto, Go Global, Renew, Turn off Global, Options...). The devices page has a status strip ("Global Chat: Off / On (58 min left)") with one-tap
// Turn on / Turn off, and a "Use for this chat" button on every device while Global is on. The old detailed dialog (ChatRemoteDialog) stays as "Options...".
// Rules (ChatRemote.cs, ChatTransportPolicy.cs, ChatEngineLink.cs): Global is OFF by default and is only armed by a tap here; it is time-boxed and shows its countdown; Auto never arms it;
// turning Global off is still the revoke; files over Global and UPnP start OFF after every arm. The text is never colour only: every state has words, and a change is announced to screen readers.
public sealed partial class MainWindow
{
    readonly Dictionary<string, Action> chatModeRefresh = new();   // device ID -> redraws the pill, the swap button and the notice of its open conversation (text only: nothing typed is lost)
    readonly Dictionary<string, string> chatLinkNote = new();      // device ID -> the last reason a tap did not work (shown under the header until the link works)
    Action? chatStripRefresh;                                      // the devices-page strip
    Microsoft.UI.Dispatching.DispatcherQueueTimer? chatModeTimer;
    Action? chatRemoteChanged;

    void ChatModeStart()
    {
        try
        {
            chatModeTimer ??= DispatcherQueue.CreateTimer();
            chatModeTimer.Interval = TimeSpan.FromSeconds(15); chatModeTimer.IsRepeating = true;   // the countdown and an expiry show within 15 s even when nothing else happens
            chatModeTimer.Tick -= ChatModeTick; chatModeTimer.Tick += ChatModeTick;
            chatModeTimer.Start();
        }
        catch { }
        if (chatRemoteChanged == null) { chatRemoteChanged = () => DispatcherQueue.TryEnqueue(ChatModeRefreshAll); ChatRemote.Changed += chatRemoteChanged; }   // armed, renewed, expired, revoked: the header follows at once
    }

    void ChatModeStop()
    {
        try { chatModeTimer?.Stop(); } catch { }
        if (chatRemoteChanged != null) { ChatRemote.Changed -= chatRemoteChanged; chatRemoteChanged = null; }
        chatModeRefresh.Clear(); chatLinkNote.Clear(); chatStripRefresh = null;
    }

    void ChatModeTick(Microsoft.UI.Dispatching.DispatcherQueueTimer t, object a) => ChatModeRefreshAll();

    void ChatModeRefreshAll()
    {
        foreach (var r in chatModeRefresh.Values.ToList()) { try { r(); } catch { } }
        try { chatStripRefresh?.Invoke(); } catch { }
    }

    /// a screen reader says what changed (the live link, the mode)
    static void ChatAnnounce(UIElement el, string text)
    {
        try { FrameworkElementAutomationPeer.FromElement(el)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "ChatLink"); } catch { }
    }

    // ---------- the conversation header: pill + one-tap swap ----------

    FrameworkElement ChatModeBar(string peer, Action render)
    {
        var icon = new FontIcon { FontSize = 13 };
        var text = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var inner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        inner.Children.Add(icon); inner.Children.Add(text);
        var pill = new Button { Content = inner, Padding = new Thickness(10, 4, 10, 4), MinHeight = 32, CornerRadius = new CornerRadius(16), Background = ChatPChip, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        var swap = new Button { Content = new FontIcon { Glyph = "\uE8AB", FontSize = 15 }, Width = 36, Height = 36, Padding = new Thickness(0), CornerRadius = new CornerRadius(18), Background = ChatPClear, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };

        var menu = new MiMenu();
        void Build()
        {
            menu.Items.Clear();
            var mode = ChatRemote.ModeOf(peer); var armed = ChatRemote.Enabled; var allowed = ChatRemote.Allows(peer);
            var dur = ChatRemote.DurationLabel(ChatRemote.ArmMinutes);
            foreach (var m in new[] { ChatLinkMode.Local, ChatLinkMode.Global, ChatLinkMode.Auto })
            {
                var mm = m;
                var item = new ToggleMenuFlyoutItem { Text = mm == ChatLinkMode.Local ? "Local (this network only)" : mm == ChatLinkMode.Global ? "Global (over the internet)" : "Auto (Local first, Global as a fallback)", IsChecked = mode == mm };
                item.Click += async (_, _) => await ChatChooseMode(peer, mm, render);
                menu.Items.Add(item);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            var expired = !armed && ChatRemote.Endpoint(peer) != null;   // the time ran out and this device is still remembered: Renew
            if (expired) { var r = new MenuFlyoutItem { Text = "Renew (" + dur + ")" }; r.Click += async (_, _) => await ChatGoGlobal(peer, render); menu.Items.Add(r); }
            else if (!(armed && allowed)) { var g = new MenuFlyoutItem { Text = "Go Global (" + dur + ")" }; g.Click += async (_, _) => await ChatGoGlobal(peer, render); menu.Items.Add(g); }
            if (armed) { var off = new MenuFlyoutItem { Text = "Turn off Global" }; off.Click += async (_, _) => await ChatTurnOffGlobal(render); menu.Items.Add(off); }
            menu.Items.Add(new MenuFlyoutSeparator());
            var opt = new MenuFlyoutItem { Text = "Options..." };
            opt.Click += async (_, _) => { if (ChatDevices.Get(peer) is { } d) { await ChatRemoteDialog(d); ChatModeRefreshAll(); } };
            menu.Items.Add(opt);
        }
        menu.Opening += (_, _) => Build();
        pill.Flyout = menu;

        string lastText = "";
        void Refresh()
        {
            var link = ChatEngine.LinkText(peer);
            var kind = ChatEngine.TransportOf(peer);
            var busy = ChatEngine.SwitchingTo(peer) != ChatTransportKind.None || ChatEngine.IsConnecting(peer);
            text.Text = link;
            icon.Glyph = busy ? "\uE895" : ChatTransportPolicy.IsGlobal(kind) ? "\uE774" : kind == ChatTransportKind.Local ? "\uE701" : "\uE711";   // the words carry the state; the icon only helps
            var mode = ChatRemote.ModeOf(peer);
            var name = "Connection: " + link + ". Mode: " + ChatTransportPolicy.ModeLabel(mode) + ". " + ChatRemote.CountdownText() + ". Opens the connection menu.";
            AutomationProperties.SetName(pill, name); ToolTipService.SetToolTip(pill, name);
            var target = ChatTransportPolicy.SwapTarget(mode, kind);
            var swapName = target == ChatLinkMode.Global ? "Switch to Global" : "Switch to Local";
            AutomationProperties.SetName(swap, swapName); ToolTipService.SetToolTip(swap, swapName);
            swap.IsEnabled = ChatEngine.SwitchingTo(peer) == ChatTransportKind.None;
            if (lastText.Length > 0 && lastText != link) ChatAnnounce(pill, link);
            lastText = link;
        }
        swap.Click += async (_, _) =>
        {
            var target = ChatTransportPolicy.SwapTarget(ChatRemote.ModeOf(peer), ChatEngine.TransportOf(peer));
            if (target == ChatLinkMode.Global) await ChatGoGlobal(peer, render); else await ChatChooseMode(peer, ChatLinkMode.Local, render);
        };
        chatModeRefresh["bar:" + peer] = Refresh; Refresh();

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(pill); bar.Children.Add(swap);
        return bar;
    }

    /// the line under the header when something needs a word or a tap: a failed swap, Global that ran out, files that are off, or why the chat waits
    FrameworkElement ChatLinkNotice(string peer, Action render)
    {
        var host = new Border { Padding = new Thickness(14, 6, 10, 6), Background = ChatPChip, Visibility = Visibility.Collapsed };
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        var btn = new Button { Style = ChatRes("MiButton"), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        Func<Task>? act = null;
        btn.Click += async (_, _) => { try { if (act != null) await act(); } catch (Exception ex) { await Msg("Global Chat", Plain.Why(ex)); } ChatModeRefreshAll(); };
        Grid.SetColumn(text, 0); Grid.SetColumn(btn, 1);
        row.Children.Add(text); row.Children.Add(btn);
        host.Child = row;

        void Refresh()
        {
            var mode = ChatRemote.ModeOf(peer); var armed = ChatRemote.Enabled; var allowed = ChatRemote.Allows(peer);
            var kind = ChatEngine.TransportOf(peer);
            if (kind != ChatTransportKind.None) chatLinkNote.Remove(peer);   // it works now: the old reason is gone
            string? msg = null, label = null; act = null;
            var busy = ChatEngine.SwitchingTo(peer) != ChatTransportKind.None;
            if (chatLinkNote.TryGetValue(peer, out var n)) msg = n;
            else if (mode == ChatLinkMode.Global && !armed) { msg = "Global is off, so this chat uses the local network only."; label = "Renew (" + ChatRemote.DurationLabel(ChatRemote.ArmMinutes) + ")"; act = () => ChatGoGlobal(peer, render); }
            else if (armed && allowed && ChatTransportPolicy.IsGlobal(kind) && !ChatRemote.FilesAllowed) { msg = ChatTransportPolicy.FilesOffNote; label = "Turn on files"; act = () => { ChatRemote.SetFiles(true); return Task.CompletedTask; }; }
            else if (kind == ChatTransportKind.None && !busy && !ChatEngine.IsConnecting(peer) && mode != ChatLinkMode.Local && (mode == ChatLinkMode.Global || armed)) msg = ChatEngine.QueuedReason(peer);
            host.Visibility = msg == null ? Visibility.Collapsed : Visibility.Visible;
            text.Text = msg ?? "";
            btn.Content = label ?? ""; btn.Visibility = label == null ? Visibility.Collapsed : Visibility.Visible;
            if (label != null) AutomationProperties.SetName(btn, label);
        }
        chatModeRefresh["note:" + peer] = Refresh; Refresh();
        return host;
    }

    // ---------- actions ----------

    async Task ChatChooseMode(string peer, ChatLinkMode m, Action render)
    {
        if (m == ChatLinkMode.Global) { await ChatGoGlobal(peer, render); return; }
        chatLinkNote.Remove(peer);
        try { var err = await ChatEngine.SwapTo(peer, m); if (err != null) chatLinkNote[peer] = err; }
        catch (Exception ex) { chatLinkNote[peer] = Plain.Why(ex); }
        ChatModeRefreshAll();
    }

    /// ONE tap: arm Global (when it is off) for the remembered duration and allow this device with the address or relay that is already known, then swap to it.
    /// When nothing is known for this device ONE plain sentence is shown; the address sheet (address, relay, Test, Save) opens only from its Options... button. A failed connect leaves the chat on what it had and says why under the header.
    async Task ChatGoGlobal(string peer, Action render, bool openAfter = false)
    {
        var d = ChatDevices.Get(peer);
        if (d == null || !d.Approved) return;
        chatLinkNote.Remove(peer);
        try
        {
            var res = ChatRemote.GoGlobal(peer);
            if (res == ChatRemote.GoGlobalResult.NeedsSetup)
            {
                // no form in the normal flow: ONE plain sentence; the address sheet is only behind Options...
                if (!await Confirm("Go Global", "Move It does not know yet how to reach " + ChatProfiles.NameOf(d) + " over the internet. Open Options... to add a way.", "Options...", "OK")) return;
                if (!await ChatGlobalSheet(d)) return;
            }
        }
        catch (Exception ex) { await Msg("Global Chat", Plain.Why(ex)); return; }
        if (openAfter) openChatPeer = peer;
        ChatModeRefreshAll();
        try { var err = await ChatEngine.SwapTo(peer, ChatLinkMode.Global); if (err != null) chatLinkNote[peer] = err; }
        catch (Exception ex) { chatLinkNote[peer] = Plain.Why(ex); }
        ChatModeRefreshAll();
        if (openAfter) render();
    }

    async Task ChatTurnOffGlobal(Action render)
    {
        if (!await Confirm("Turn off Global Chat?", "Chats over the internet close now and the allowed devices and the relay are forgotten on this laptop. A remembered address stays only if you chose \"Remember this address\".", "Turn off", "Cancel")) return;
        try { ChatRemote.SetEnabled(false); } catch (Exception ex) { await Msg("Global Chat", Plain.Why(ex)); }
        ChatModeRefreshAll(); render();
    }

    /// the ONE compact sheet, shown only when nothing is known for this device: address (prefilled), relay, Test, Remember, Save. true = Global is armed and the device allowed.
    async Task<bool> ChatGlobalSheet(ChatDevice d)
    {
        if (dialogOpen) return false;
        dialogOpen = true;
        try
        {
            var (addr0, relay0) = ChatRemote.KnownSetup(d.Id);
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock { Text = "Chat with " + ChatProfiles.NameOf(d) + " over the internet for " + ChatRemote.DurationLabel(ChatRemote.ArmMinutes) + ". Type the address of that device (a router port-forward to port " + ChatRemote.DefaultPort + ", or a VPN address) or a relay you run. Move It has no server of its own.", TextWrapping = TextWrapping.Wrap });
            var tb = new TextBox { Text = addr0, MaxLength = 253, PlaceholderText = "name.example.com:50621 or 203.0.113.5:50621" };
            AutomationProperties.SetName(tb, "Address of this device");
            var rb = new TextBox { Text = relay0, MaxLength = 253, PlaceholderText = "relay.example.com:" + ChatRemote.DefaultRelayPort + " (optional)" };
            AutomationProperties.SetName(rb, "Relay address, optional");
            var result = new TextBlock { TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);
            var test = new Button { Content = "Test" };
            test.Click += async (_, _) =>
            {
                test.IsEnabled = false; result.Text = "Testing...";
                try { result.Text = tb.Text.Trim().Length > 0 ? await ChatRemote.Test(tb.Text) : rb.Text.Trim().Length > 0 ? await ChatEngine.TestRelay(rb.Text) : "Type an address or a relay first."; }
                catch { result.Text = "The test could not run."; }
                finally { test.IsEnabled = true; }
            };
            var remember = new CheckBox { Content = "Remember this address (sealed on this laptop, even after Global is turned off)", IsChecked = ChatRemote.RememberSetup };
            body.Children.Add(tb); body.Children.Add(rb); body.Children.Add(test); body.Children.Add(result); body.Children.Add(remember);
            var ok = false;
            var dlg = new MiDialog
            {
                PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14), Title = "Go Global", Content = body,
                PrimaryButtonText = "Turn on and save", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            };
            dlg.PrimaryButtonClick += (_, a) =>
            {
                try
                {
                    ChatRemote.ArmWithSetup(d.Id, tb.Text, rb.Text, remember.IsChecked == true);   // all or nothing: on any error nothing stays armed or allowed
                    ok = true;
                }
                catch (Exception ex) { result.Text = Plain.Why(ex); a.Cancel = true; }   // the sheet stays open with the reason
            };
            await dlg.ShowAsync();
            return ok;
        }
        finally { dialogOpen = false; }
    }

    // ---------- the devices page ----------

    /// the top strip of the devices page: "Global Chat: Off" or "On (58 min left)" with one-tap Turn on / Turn off, and the detailed options
    void AddChatGlobalStrip(StackPanel root, Action render)
    {
        var title = new TextBlock { FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        var sub = new TextBlock { Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap };
        var toggle = new Button { Style = ChatRes("MiPrimaryButton"), Height = 36, CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        var options = new Button { Content = "Options...", Style = ChatRes("MiButton"), Height = 36, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(options, "Global Chat options: remote access settings");

        string lastTitle = "";
        void Refresh()
        {
            var on = ChatRemote.Enabled;
            title.Text = on ? "Global Chat: On (" + ChatRemote.RemainingText() + ")" : "Global Chat: Off";
            sub.Text = on ? "Allowed devices can chat with this laptop over the internet. It switches itself off when the time is over." : "Off: nothing is sent to the internet. Turn it on to chat with a paired device from anywhere.";
            var dur = ChatRemote.DurationLabel(ChatRemote.ArmMinutes);
            toggle.Content = on ? "Turn off" : "Turn on (" + dur + ")";
            AutomationProperties.SetName(toggle, on ? "Turn off Global Chat" : "Turn on Global Chat for " + dur);
            if (lastTitle.Length > 0 && (lastTitle.StartsWith("Global Chat: Off") != title.Text.StartsWith("Global Chat: Off"))) ChatAnnounce(title, title.Text);
            lastTitle = title.Text;
        }
        toggle.Click += async (_, _) =>
        {
            try
            {
                if (ChatRemote.Enabled) { await ChatTurnOffGlobal(render); return; }
                ChatRemote.SetEnabled(true, ChatRemote.ArmMinutes);
            }
            catch (Exception ex) { await Msg("Global Chat", Plain.Why(ex)); }
            render();
        };
        options.Click += async (_, _) => { await ChatGlobalOptions(); render(); };

        var left = new StackPanel { Spacing = 2 };
        left.Children.Add(title); left.Children.Add(sub);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(toggle); buttons.Children.Add(options);
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(left, 0); Grid.SetColumn(buttons, 1);
        grid.Children.Add(left); grid.Children.Add(buttons);
        chatStripRefresh = Refresh; Refresh();
        root.Children.Add(new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(12), Background = ChatPBar, BorderBrush = ChatPLine, BorderThickness = new Thickness(1), Child = grid });
    }

    /// "Options...": the detailed remote access dialog of one device (relay, UPnP, files, duration, address), as before
    async Task ChatGlobalOptions()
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
        dlg = new MiDialog { Title = "Global Chat options", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = list, MaxHeight = 360 }, CloseButtonText = "Close", XamlRoot = Content.XamlRoot };
        try { await dlg.ShowAsync(); } catch { }
        if (pick != null) await ChatRemoteDialog(pick);
    }

    /// on the devices page, while Global is on: one tap makes this device's chat use Global (and opens the chat)
    Button ChatUseGlobalButton(ChatDevice d, Action render)
    {
        var using_ = ChatRemote.Allows(d.Id) && ChatRemote.ModeOf(d.Id) == ChatLinkMode.Global;
        var b = new Button { Content = using_ ? "Using Global" : "Use for this chat", Style = ChatRes("MiButton"), Height = 36, IsEnabled = !using_ };
        AutomationProperties.SetName(b, (using_ ? "Using Global for the chat with " : "Use Global for the chat with ") + ChatProfiles.NameOf(d));
        b.Click += async (_, _) => await ChatGoGlobal(d.Id, render, openAfter: true);
        return b;
    }
}
