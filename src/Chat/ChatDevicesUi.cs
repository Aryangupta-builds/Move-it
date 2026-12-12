using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace MoveIt;

// Local Chat, first page: pair devices (QR or pasted invitation), name them, remove them. It is opened from More features > Local Chat.
// Phase 3 adds one-to-one messages inside each device card (ChatMessagesUi.cs). Phase 1 made the trusted device list; Phase 2 adds the Groups part below it (ChatGroupsUi.cs).
public sealed partial class MainWindow
{
    async void ChatDevices_Click(object s, RoutedEventArgs e) => await OpenChat(null);

    // start: null = the chooser, or the title of one of its cards
    async Task OpenChat(string? start)
    {
        if (toolBusy || !cfg.ChatEnabled) return;
        ChatPairAbort(); ChatPairNet.Stop(); ChatOffer.Stop(); ChatGroupSync.Stop(); ChatServerJoin.Stop();
        StartChatEngine();
        if (ChatLockOn() && !await ChatVerify()) return;
        await ShowToolPage(start ?? "Chat", ChatLockWrap(BuildChatChooser(start)), onClose: () => { ChatPairAbort(); ChatPairNet.Stop(); ChatOffer.Stop(); ChatGroupSync.Stop(); ChatServerJoin.Stop(); StopChatEngine(); chatLockHost = null; chatLockPage = null; });
    }

    /// the small card at the top: one primary button starts the pairing steps
    FrameworkElement BuildChatPairEntry(Action render)
    {
        var g = new Grid { ColumnSpacing = 14 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = "Devices & groups", FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        tx.Children.Add(title);
        tx.Children.Add(new TextBlock { Text = "Pair a device, or create and join a server. Both devices need Move It open on the same Wi-Fi, a cable or USB tethering.", FontSize = 13, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap });
        var pair = new Button { Content = "Pair new device", Style = ChatRes("MiPrimaryButton"), Height = 42, CornerRadius = new CornerRadius(21), Padding = new Thickness(20, 0, 20, 0), VerticalAlignment = VerticalAlignment.Center };
        pair.Click += (_, _) => ChatPairStart(render);
        Grid.SetColumn(tx, 0); Grid.SetColumn(pair, 1);
        g.Children.Add(tx); g.Children.Add(pair);
        return new Border { Padding = new Thickness(16), CornerRadius = new CornerRadius(12), Background = ChatPBar, BorderBrush = ChatPLine, BorderThickness = new Thickness(1), Child = g };
    }

    bool chatPairOnly;       // no paired device: only the centred "Pair a device" screen (no list, no empty conversation)
    bool chatWasPairOnly;
    static bool ChatNoDevices() { try { return !ChatDevices.All().Any(d => d.Approved); } catch { return false; } }

    static Style ChatRes(string key) => (Style)Application.Current.Resources[key];

    FrameworkElement BuildChatDevicesPanel()
    {
        var root = new StackPanel { Spacing = 14, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Center };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

        void Render()
        {
            root.Children.Clear(); chatPresenceLabels.Clear();
            UpdateChatTheme();
            chatPairOnly = ChatNoDevices();
            if (chatPairOnly)   // nothing is paired yet: go straight to pairing. The last device removed brings the person back here too.
            {
                openChatPeer = null;
                if (chatPair == null) { chatPair = new ChatPairFlow(); chatPairRender = Render; }
            }
            else if (chatWasPairOnly && chatWide && openChatPeer == null)   // the first device was just paired: open its chat beside the list
            {
                try { var first = ChatListItems().FirstOrDefault(i => !i.Group) ?? ChatListItems().FirstOrDefault(); if (first != null) openChatPeer = first.Key; } catch { }
            }
            chatWasPairOnly = chatPairOnly;
            root.VerticalAlignment = chatPairOnly ? VerticalAlignment.Center : VerticalAlignment.Top;
            if (openChatPeer != null)   // the open conversation: wide window = beside the list on the left, narrow window = it replaces the page (Back arrow in its header)
            {
                var conv = BuildChatConversationView(openChatPeer, Render);
                if (conv != null)
                {
                    scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;   // the conversation scrolls inside itself: header and composer stay in place
                    scroll.Content = conv;
                    chatNarrowConv = chatWide ? null : conv;
                    if (!chatWide) ChatFitNarrow(RootGrid.ActualWidth, RootGrid.ActualHeight);
                    ChatSideSoon();
                    return;
                }
                openChatPeer = null; root.Children.Clear(); chatPresenceLabels.Clear();   // it is gone (removed, deleted or locked): the normal page
            }
            chatNarrowConv = null;
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            if (!ReferenceEquals(scroll.Content, root)) scroll.Content = root;
            if (chatPair != null)   // the pairing steps (ChatPairingUi.cs) take the whole page until they end
            {
                root.MaxWidth = 560; root.Children.Add(chatPair.Host); ChatPairDraw(); ChatWorkspaceAfter(root);
                return;
            }
            root.MaxWidth = 620;
            root.Children.Add(BuildChatPairEntry(Render));

            AddChatTabs(root, Render, ChatDevices.All().Count(d => d.Approved), ChatGroups.All().Count);
            if (chatTab == "groups") AddChatGroups(root, Render);
            else
            {
                AddChatDeviceList(root, Render);
                AddChatBackground(root, Render);
                AddChatLockSwitch(root, Render);
                AddChatGlobal(root);
            }
            ChatWorkspaceAfter(root);
        }

        chatRender = Render;
        ChatWorkspaceStart();
        Render();
        return BuildChatWorkspace(scroll);
    }

    async Task ShowChatInvite(StackPanel host, Action refresh, string? groupId = null)
    {
        host.Children.Clear();
        string? link;
        try
        {
            link = ChatPairNet.Host(DeviceName, AskChatApproval, d =>
                DispatcherQueue.TryEnqueue(() => { try { ChatDevices.Save(d); } catch { } refresh(); }), ChatIncomplete, groupId);
        }
        catch (Exception ex) { await Msg("Could not start", ex.Message); return; }
        if (link == null) { await Msg("No network", "Join Wi-Fi, plug in a cable or turn on USB tethering first."); return; }

        var groupName = groupId == null ? null : ChatGroups.Get(groupId)?.Name;
        host.Children.Add(new TextBlock { Text = (groupName == null ? "Scan this on the other device." : "Scan this on the other device to add it to \"" + groupName + "\".") + " It works once, for 5 minutes.", Style = ChatRes("MiBody"), TextWrapping = TextWrapping.Wrap });
        try
        {
            var png = new PngByteQRCode(new QRCodeGenerator().CreateQrCode(link, QRCodeGenerator.ECCLevel.M)).GetGraphic(8);
            var ms = new InMemoryRandomAccessStream(); await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
            var bi = new BitmapImage(); await bi.SetSourceAsync(ms);
            host.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), Padding = new Thickness(10), CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center,
                Child = new Image { Source = bi, Width = 240, Height = 240 } });
        }
        catch { }
        var copy = new Button { Content = "Copy invitation", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += (_, _) => { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(link); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); };
        var stop = new Button { Content = "Stop invitation", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        stop.Click += (_, _) => { ChatPairNet.Stop(); host.Children.Clear(); host.Visibility = Visibility.Collapsed; };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(copy); row.Children.Add(stop); host.Children.Add(row);
        host.Visibility = Visibility.Visible;
    }

    // the owner approved, but the other device never confirmed (it was closed or the network broke): nothing was added
    void ChatIncomplete() => DispatcherQueue.TryEnqueue(async () => { if (!dialogOpen) await Msg("Pairing was not completed", "The other device did not confirm, so nothing was added. Try again."); });

    // the owner decides: name, platform, a short part of the device ID and the 6-digit code that the other screen shows too
    Task<bool> AskChatApproval(ChatPairing.Pending p)
    {
        var tcs = new TaskCompletionSource<bool>();
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (dialogOpen) { tcs.TrySetResult(false); return; }
            dialogOpen = true;
            try
            {
                var r = await new ContentDialog
                { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14), 
                    Title = "Add " + p.Request.Name + "?",
                    Content = new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = (p.Request.Platform == "android" ? "Android" : "Windows") + " device  •  ID " + p.DeviceId[..Math.Min(12, p.DeviceId.Length)] +
                               (p.Request.GroupId.Length == 0 ? "" : "\n\nIt asks to join the group \"" + (ChatGroups.Get(p.Request.GroupId)?.Name ?? "?") + "\"" +
                                   (ChatGroups.Get(p.Request.GroupId)?.Revoked.Contains(p.DeviceId) == true ? " (it was removed from this group before)" : "") + ".") +
                               "\n\nApprove only if it shows the same code:\n\n" + p.CheckCode
                    },
                    PrimaryButtonText = "Approve", CloseButtonText = "Reject", DefaultButton = ContentDialogButton.Close,
                    XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
                }.ShowAsync();
                tcs.TrySetResult(r == ContentDialogResult.Primary);
            }
            catch { tcs.TrySetResult(false); }
            finally { dialogOpen = false; }
        });
        return tcs.Task;
    }

    // [groupId] set: the code must be a "Join: show my QR" code, and this laptop (the owner) invites that device into THAT group
    async Task JoinChat(string link, TextBlock status, Action refresh, string? groupId = null)
    {
        status.Visibility = Visibility.Visible; status.Text = "Connecting…";
        if (link.Trim().StartsWith("moveit://sync#")) { status.Text = "This is a group update code. Use \"Get a group update\" in the Groups part."; return; }
        if (groupId != null && !link.Trim().StartsWith("moveit://join#")) { status.Text = "Paste the code that the other device shows under \"Join: show my QR\"."; return; }
        if (link.Trim().StartsWith("moveit://join#"))   // the other device shows a QR / code: this laptop is the owner and sends its invitation
        {
            string? mine = null;
            try
            {
                mine = ChatPairNet.Host(DeviceName, AskChatApproval, d => DispatcherQueue.TryEnqueue(() => { try { ChatDevices.Save(d); } catch { } refresh(); }), ChatIncomplete, groupId);
                if (mine == null) { status.Text = "No network. Join Wi-Fi, plug in a cable or turn on USB tethering first."; return; }
                await ChatOffer.Push(link, mine, CancellationToken.None);
                status.Text = "Sent. When the other device shows a code, compare it with the one here and approve.";
            }
            catch (Exception ex) { if (mine != null) ChatPairNet.Stop(); status.Text = ex.Message; }
            return;
        }
        try
        {
            await ChatPairNet.Join(link, DeviceName, code => DispatcherQueue.TryEnqueue(() => status.Text = $"Check that the other device shows {code}. Then approve it there."), ChatDevices.Save, CancellationToken.None,
                g => DispatcherQueue.TryEnqueue(() => { status.Text = g == null ? "Paired, but the group could not be verified. Ask the owner for a new invitation." : "Paired. You joined the group \"" + g.Name + "\"."; refresh(); }));
            if (!link.Contains("pair#2.")) { status.Text = "Paired."; }
            refresh();
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    // this laptop cannot scan: it shows a QR, the phone scans it and sends its one-time invitation, then the normal pairing runs
    async Task ShowChatOffer(StackPanel panel, Action refresh)
    {
        panel.Children.Clear();
        var info = new TextBlock { Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap };
        string? link;
        try { link = ChatOffer.Host(invite => DispatcherQueue.TryEnqueue(async () => await AcceptOffered(invite, info, panel, refresh))); }
        catch (Exception ex) { await Msg("Could not start", ex.Message); return; }
        if (link == null) { await Msg("No network", "Join Wi-Fi, plug in a cable or turn on USB tethering first."); return; }

        panel.Children.Add(new TextBlock { Text = "Open Local Chat on the phone, choose \"Join: scan a QR\" and scan this. It works once, for 5 minutes.", Style = ChatRes("MiBody"), TextWrapping = TextWrapping.Wrap });
        try
        {
            var png = new PngByteQRCode(new QRCodeGenerator().CreateQrCode(link, QRCodeGenerator.ECCLevel.M)).GetGraphic(8);
            var ms = new InMemoryRandomAccessStream(); await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
            var bi = new BitmapImage(); await bi.SetSourceAsync(ms);
            panel.Children.Add(new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), Padding = new Thickness(10), CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center,
                Child = new Image { Source = bi, Width = 240, Height = 240 } });
        }
        catch { }
        panel.Children.Add(info);
        var copy = new Button { Content = "Copy code (for another laptop)", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += (_, _) => { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(link); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); };
        var stop = new Button { Content = "Stop", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        stop.Click += (_, _) => { ChatOffer.Stop(); panel.Children.Clear(); panel.Visibility = Visibility.Collapsed; };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(copy); row.Children.Add(stop); panel.Children.Add(row);
        panel.Visibility = Visibility.Visible;
    }

    // another device scanned the QR and sent its invitation: ask once, then join it (it is the owner and must approve; both screens show the same code)
    async Task AcceptOffered(string invite, TextBlock info, StackPanel panel, Action refresh)
    {
        var id = invite.Split('|')[0].Split('.').ElementAtOrDefault(1) ?? "";
        if (!await Confirm("Add this laptop to another device?", "A device whose ID starts with " + id[..Math.Min(12, id.Length)] + " scanned your code and wants to add this laptop. Continue only if you just scanned it with your own phone or laptop.", "Continue", "Cancel"))
        { panel.Children.Clear(); panel.Visibility = Visibility.Collapsed; return; }
        info.Text = "Connecting…";
        try
        {
            await ChatPairNet.Join(invite, DeviceName, code => DispatcherQueue.TryEnqueue(() => info.Text = $"Check that the other device shows {code}. Then approve it there."), ChatDevices.Save, CancellationToken.None,
                g => DispatcherQueue.TryEnqueue(() => { info.Text = g == null ? "Paired, but the group could not be verified. Ask the owner for a new invitation." : "Paired. You joined the group \"" + g.Name + "\"."; refresh(); }));
            if (!invite.Contains("pair#2.")) { info.Text = "Paired."; }
            refresh();
        }
        catch (Exception ex) { info.Text = ex.Message; }
    }

    async Task RenameChatDevice(ChatDevice d)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        try
        {
            var tb = new TextBox { Text = d.Nickname, MaxLength = 40, PlaceholderText = d.Name };
            var r = await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = "Nickname (only you see it)", Content = tb, PrimaryButtonText = "Save", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            if (r == ContentDialogResult.Primary) ChatDevices.Save(d with { Nickname = tb.Text.Trim() });
        }
        finally { dialogOpen = false; }
    }
}
