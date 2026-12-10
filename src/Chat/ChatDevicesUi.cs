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
    async void ChatDevices_Click(object s, RoutedEventArgs e)
    {
        if (toolBusy) return;
        ChatPairNet.Stop(); ChatOffer.Stop(); ChatGroupSync.Stop();
        StartChatEngine();
        if (ChatLockOn() && !await ChatVerify()) return;
        await ShowToolPage("Local Chat", ChatLockWrap(BuildChatDevicesPanel()), onClose: () => { ChatPairNet.Stop(); ChatOffer.Stop(); ChatGroupSync.Stop(); StopChatEngine(); chatLockHost = null; chatLockPage = null; });
    }

    static Style ChatRes(string key) => (Style)Application.Current.Resources[key];

    FrameworkElement BuildChatDevicesPanel()
    {
        var root = new StackPanel { Spacing = 14, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Center };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

        void Render()
        {
            root.Children.Clear(); chatPresenceLabels.Clear();
            if (chatWide && openChatPeer != null)   // wide window: only the open conversation (the list of conversations is on the left)
            {
                root.MaxWidth = 700;
                if (RenderChatFocus(root, Render)) { ChatWorkspaceAfter(root); return; }
                openChatPeer = null; root.Children.Clear(); chatPresenceLabels.Clear();   // it is gone (removed, deleted or locked): the normal page
            }
            root.MaxWidth = 620;
            root.Children.Add(new TextBlock { Text = "Pair your devices first. Both devices need Move It open on the same Wi-Fi, a cable or USB tethering. A laptop cannot scan a QR code: to add THIS laptop to a phone, choose \"Join: show my QR\" and scan it with the phone. To chat, open \"Messages\" on a paired device: both devices need this page open.", Style = ChatRes("MiBody"), Opacity = 0.75, TextWrapping = TextWrapping.Wrap });

            AddChatBackground(root, Render);
            AddChatLockSwitch(root, Render);

            var status = new TextBlock { Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            var hostPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };

            var show = new Button { Content = "Add a device: show my QR", Style = ChatRes("MiPrimaryButton"), HorizontalAlignment = HorizontalAlignment.Stretch, Height = 48 };
            show.Click += async (_, _) => await ShowChatInvite(hostPanel, Render);
            root.Children.Add(show);
            root.Children.Add(hostPanel);

            var offerPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
            var offerBtn = new Button { Content = "Join: show my QR (a phone scans it)", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Stretch, Height = 48 };
            offerBtn.Click += async (_, _) => await ShowChatOffer(offerPanel, Render);
            root.Children.Add(offerBtn);
            root.Children.Add(offerPanel);

            root.Children.Add(new TextBlock { Text = "Or paste an invitation or code from the other device", Style = ChatRes("MiSubhead"), Margin = new Thickness(0, 8, 0, 0) });
            var box = new TextBox { PlaceholderText = "moveit://…", AcceptsReturn = false };
            var join = new Button { Content = "Join", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
            join.Click += async (_, _) =>
            {
                join.IsEnabled = false;
                try { await JoinChat(box.Text, status, Render); } finally { join.IsEnabled = true; }
            };
            root.Children.Add(box); root.Children.Add(join); root.Children.Add(status);

            var devices = ChatDevices.All().Where(d => d.Approved).OrderBy(d => (d.Nickname.Length > 0 ? d.Nickname : d.Name), StringComparer.CurrentCultureIgnoreCase).ToList();
            root.Children.Add(new TextBlock { Text = devices.Count == 0 ? "No paired devices yet." : "Paired devices", Style = ChatRes("MiSubhead"), Margin = new Thickness(0, 12, 0, 0) });
            foreach (var d in devices)
            {
                var card = new StackPanel { Spacing = 6 };
                card.Children.Add(new TextBlock { Text = d.Nickname.Length > 0 ? d.Nickname : d.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                card.Children.Add(new TextBlock { Text = (d.Platform == "android" ? "Android" : "Windows") + "  •  " + d.Name + "  •  ID " + d.Id[..Math.Min(12, d.Id.Length)] + "  •  Paired " + DateTimeOffset.FromUnixTimeMilliseconds(d.LastSeen).LocalDateTime.ToString("g"), Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
                var presence = new TextBlock { Text = ChatPresenceText(d.Id), Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap };
                chatPresenceLabels[d.Id] = presence; card.Children.Add(presence);
                card.Children.Add(new TextBlock { Text = ChatSecurityText(d), Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var nick = new Button { Content = "Nickname", Style = ChatRes("MiButton") };
                nick.Click += async (_, _) => { await RenameChatDevice(d); Render(); };
                var remove = new Button { Content = "Remove", Style = ChatRes("MiButton") };
                remove.Click += async (_, _) =>
                {
                    var inGroups = ChatGroups.OwnedWith(d.Id);
                    var extra = inGroups.Count == 0 ? "" : $" It will also be removed from {inGroups.Count} of your groups and their key version goes up.";
                    if (!await Confirm("Remove this device?", $"\"{(d.Nickname.Length > 0 ? d.Nickname : d.Name)}\" will no longer be trusted for chat on this laptop. It can be paired again later with a new invitation." + extra, "Remove", "Cancel")) return;
                    ChatGroups.RevokeEverywhere(d.Id);
                    ChatDevices.Remove(d.Id); ChatSafety.Forget(d.Id); ChatRelaySecret.Forget(d.Id); ChatReadMarks.Forget(d.Id); ChatEngine.Disconnect(d.Id); Render();   // its chat session ends with it
                };
                var msgBtn = new Button { Content = openChatPeer == d.Id ? "Close messages" : "Messages", Style = ChatRes("MiPrimaryButton") };
                msgBtn.Click += (_, _) => { openChatPeer = openChatPeer == d.Id ? null : d.Id; Render(); };
                var safety = new Button { Content = "Safety number", Style = ChatRes("MiButton") };
                safety.Click += async (_, _) => { await ShowSafetyNumber(d); Render(); };
                row.Children.Add(msgBtn); row.Children.Add(nick); row.Children.Add(safety); row.Children.Add(remove); card.Children.Add(row);
                if (openChatPeer == d.Id) AddChatConversation(card, d, Render);
                root.Children.Add(new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(14), Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"], Child = card });
            }

            AddChatGroups(root, Render);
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
                {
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
            var r = await new ContentDialog { Title = "Nickname (only you see it)", Content = tb, PrimaryButtonText = "Save", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            if (r == ContentDialogResult.Primary) ChatDevices.Save(d with { Nickname = tb.Text.Trim() });
        }
        finally { dialogOpen = false; }
    }
}
