using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace MoveIt;

// Local Chat, groups (Phase 2): the Groups part of the Local Chat page. Create a group, add paired devices, set roles and permissions, remove devices,
// rotate the key version (a new group key, ChatGroupKeys.cs). Only the owner (the device that made the group) changes it.
public sealed partial class MainWindow
{
    string? openChatGroup;

    static string ChatRoleText(string role) => role == GroupRole.Owner ? "Owner" : role == GroupRole.Admin ? "Administrator" : "Member";

    static string ChatDeviceLabel(string id, string fallbackName)
    {
        var known = ChatDevices.Get(id);
        return known != null ? (known.Nickname.Length > 0 ? known.Nickname : ChatProfiles.Peer(known.Id) is { Name.Length: > 0 } kp ? kp.Name : fallbackName) : fallbackName;
    }

    async Task<string?> AskChatText(string title, string value, string placeholder)
    {
        if (dialogOpen) return null;
        dialogOpen = true;
        try
        {
            var tb = new TextBox { Text = value, MaxLength = 40, PlaceholderText = placeholder };
            var r = await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = title, Content = tb, PrimaryButtonText = "Save", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            return r == ContentDialogResult.Primary ? tb.Text.Trim() : null;
        }
        finally { dialogOpen = false; }
    }

    /// the owner picks which disappearing-message timers the group allows. Returns the mask (0 = no restriction), or -1 when cancelled.
    async Task<int> AskChatTimerPolicy(int mask)
    {
        if (dialogOpen) return -1;
        dialogOpen = true;
        try
        {
            var panel = new StackPanel { Spacing = 4 };
            panel.Children.Add(new TextBlock { Text = "Members can only choose the timers you tick. A message with a timer that is not ticked is kept for the longest ticked timer that is not longer, and the same is applied on every device that has the new group update. Messages already sent are not changed.", TextWrapping = TextWrapping.Wrap, Style = ChatRes("MiCaption") });
            var boxes = new List<CheckBox>();
            for (int i = 0; i < GroupTtl.Options.Length; i++)
            {
                var cb = new CheckBox { Content = GroupTtl.Labels[i], IsChecked = mask == 0 || (mask & (1 << i)) != 0 };
                boxes.Add(cb); panel.Children.Add(cb);
            }
            var r = await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = "Allowed timers", Content = panel, PrimaryButtonText = "Save", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            if (r != ContentDialogResult.Primary) return -1;
            int m = 0;
            for (int i = 0; i < boxes.Count; i++) if (boxes[i].IsChecked == true) m |= 1 << i;
            if (m == 0) { await Msg("Allowed timers", "Tick at least one timer."); return -1; }
            return m == GroupTtl.AllBits ? 0 : m;
        }
        finally { dialogOpen = false; }
    }

    // runs one group change; a refused change shows its reason, then the page is drawn again from what is really stored
    async void ChatGroupDo(Action change, Action render)
    {
        try { change(); }
        catch (Exception ex) { await Msg("Could not change the group", ex.Message); }
        render();
    }

    void AddChatGroups(StackPanel root, Action render)
    {
        var me = ChatId.DeviceId();
        const string about = "A group is a private set of your devices. The device that creates it is the owner: only the owner adds or removes devices and decides what each one may do. " +
                   "When the owner changes a group (for example removes a device), the other devices only know after they get a group update: the owner shows a code, they paste it under \"Get a group update\". Until then a device keeps its old copy. Group messages are encrypted with a group key that the owner makes and hands to each device over its own encrypted connection. The key version goes up when a device is added or removed or the owner rotates it, and then the owner makes a new key: a removed device does not get it.";
        async Task CreateGroup()
        {
            var n = await AskChatText("Group name", "", "My Devices");
            if (string.IsNullOrWhiteSpace(n)) return;
            try { openChatGroup = ChatGroups.Create(n, DeviceName).Id; }
            catch (Exception ex) { await Msg("Could not create the group", ex.Message); }
            render();
        }

        var create = new Button { Content = "Create a group", Style = ChatRes("MiPrimaryButton"), Height = 40, CornerRadius = new CornerRadius(20), Padding = new Thickness(20, 0, 20, 0) };
        create.Click += async (_, _) => await CreateGroup();

        var syncBox = new TextBox { PlaceholderText = "Group update code: moveit://sync#…", AcceptsReturn = false };
        var syncStatus = new TextBlock { Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var syncGet = new Button { Content = "Get a group update", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        syncGet.Click += async (_, _) =>
        {
            syncGet.IsEnabled = false;
            try { await GetGroupUpdate(syncBox.Text, syncStatus, render); } finally { syncGet.IsEnabled = true; }
        };
        var syncPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        syncPanel.Children.Add(syncBox); syncPanel.Children.Add(syncGet); syncPanel.Children.Add(syncStatus);
        var syncToggle = new Button { Content = "Get a group update", Style = ChatRes("MiButton"), Height = 40, CornerRadius = new CornerRadius(20), Padding = new Thickness(18, 0, 18, 0), Background = ChatPClear, BorderBrush = ChatPLine, BorderThickness = new Thickness(1) };
        syncToggle.Click += (_, _) => syncPanel.Visibility = syncPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        var info = ChatIconButton("\uE946", "How groups work", () => { _ = Msg("How groups work", about); }, 40);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        bar.Children.Add(create); bar.Children.Add(syncToggle); bar.Children.Add(info);
        root.Children.Add(bar);
        root.Children.Add(syncPanel);

        var groups = ChatGroups.All();
        if (groups.Count == 0) root.Children.Add(ChatEmptyState("\uE716", "No groups yet", "A group is a private set of your devices. Create one to chat with several devices at once.", "Create a group", () => { _ = CreateGroup(); }));
        foreach (var g in groups)
        {
            bool intact = ChatGroups.Intact(g);
            bool mine = intact && g.OwnerId == me;
            bool open = openChatGroup == g.Id;
            var card = new StackPanel { Spacing = 10 };
            var head = new Grid { ColumnSpacing = 12 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var avatar = ChatAvatar(g.Name, 46, group: true);
            var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            tx.Children.Add(new TextBlock { Text = g.Name, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            tx.Children.Add(new TextBlock
            {
                FontSize = 12, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap,
                Text = intact ? g.Members.Count + (g.Members.Count == 1 ? " device" : " devices") + "  •  Key version " + g.Epoch + "  •  " + (mine ? "You are the owner" : "Owner: " + ChatDeviceLabel(g.OwnerId, GroupRules.Find(g, g.OwnerId)?.Name ?? "another device"))
                             : "Locked: this group was changed outside Move It, or an older copy was put back. Nobody is trusted through it. You can delete it."
            });
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            if (intact)
            {
                var gkey = "g:" + g.Id;
                bool msgOpen = openChatPeer == gkey;
                var gm = new Button { Content = msgOpen ? "Close" : "Messages", Style = ChatRes("MiPrimaryButton"), Height = 36, CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 0, 16, 0) };
                AutomationProperties.SetName(gm, (msgOpen ? "Close messages of " : "Messages of ") + g.Name);
                gm.Click += (_, _) => { openChatPeer = msgOpen ? null : gkey; render(); };
                top.Children.Add(gm);
            }
            var toggle = new Button { Content = open ? "Close info" : "Group info", Style = ChatRes("MiButton"), Height = 36, CornerRadius = new CornerRadius(18), Padding = new Thickness(14, 0, 14, 0), Background = ChatPClear, BorderBrush = ChatPLine, BorderThickness = new Thickness(1) };
            AutomationProperties.SetName(toggle, (open ? "Close info of " : "Group info of ") + g.Name);
            toggle.Click += (_, _) => { openChatGroup = open ? null : g.Id; render(); };
            top.Children.Add(toggle);
            var bin = ChatIconButton("\uE74D", "Delete group " + g.Name, async () =>
            {
                if (!await Confirm("Delete this group?", $"\"{g.Name}\" is deleted from this laptop. Paired devices stay paired.", "Delete", "Cancel")) return;
                ChatGroups.Delete(g.Id); openChatGroup = null; if (openChatPeer == "g:" + g.Id) openChatPeer = null; render();
            }, 36);
            top.Children.Add(bin);
            Grid.SetColumn(avatar, 0); Grid.SetColumn(tx, 1); Grid.SetColumn(top, 2);
            head.Children.Add(avatar); head.Children.Add(tx); head.Children.Add(top);
            card.Children.Add(head);
            if (intact && openChatPeer == "g:" + g.Id) AddGroupConversation(card, g, render);
            if (open) AddChatGroupDetail(card, g, intact, mine, render);
            root.Children.Add(new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(12), Background = ChatPBar, BorderBrush = ChatPLine, BorderThickness = new Thickness(1), Child = card });
        }
    }

    void AddChatGroupDetail(StackPanel card, ChatGroup g, bool intact, bool mine, Action render)
    {
        var me = ChatId.DeviceId();
        if (intact && !mine) card.Children.Add(new TextBlock { Text = "Only the owner of this group can change it.", Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });

        if (intact)
        {
            var members = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var m in g.Members.OrderBy(x => x.Role == GroupRole.Owner ? 0 : x.Role == GroupRole.Admin ? 1 : 2).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var box = new StackPanel { Spacing = 6 };
                var who = ChatDeviceLabel(m.Id, m.Name) + (m.Id == me ? " (this laptop)" : "");
                box.Children.Add(new TextBlock { Text = who, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                box.Children.Add(new TextBlock { Text = ChatRoleText(m.Role) + "  •  " + (m.Platform == "android" ? "Android" : "Windows") + "  •  ID " + m.Id[..Math.Min(12, m.Id.Length)], Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
                if (mine && m.Role != GroupRole.Owner)
                {
                    var perms = new (int Bit, string Text)[]
                    {
                        (GroupPerm.SendMessages, "Send messages"), (GroupPerm.SendFiles, "Send files"), (GroupPerm.CreateInvites, "Create invitations"),
                        (GroupPerm.ApproveDevices, "Approve new devices"), (GroupPerm.RemoveMembers, "Remove members")
                    };
                    var boxes = new List<CheckBox>();
                    foreach (var p in perms)
                    {
                        var cb = new CheckBox { Content = p.Text, IsChecked = (m.Perms & p.Bit) != 0, MinWidth = 0 };
                        cb.Click += (_, _) =>
                        {
                            int mask = 0;
                            for (int i = 0; i < perms.Length; i++) if (boxes[i].IsChecked == true) mask |= perms[i].Bit;
                            ChatGroupDo(() => ChatGroups.SetPerms(g.Id, m.Id, mask), render);
                        };
                        boxes.Add(cb); box.Children.Add(cb);
                    }
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    if (m.Role == GroupRole.Admin || g.AdminsEnabled)
                    {
                        var role = new Button { Content = m.Role == GroupRole.Admin ? "Make member" : "Make administrator", Style = ChatRes("MiButton") };
                        role.Click += (_, _) => ChatGroupDo(() => ChatGroups.SetRole(g.Id, m.Id, m.Role == GroupRole.Admin ? GroupRole.Member : GroupRole.Admin), render);
                        row.Children.Add(role);
                    }
                    var remove = new Button { Content = "Remove", Style = ChatRes("MiButton") };
                    remove.Click += async (_, _) =>
                    {
                        if (!await Confirm("Remove this device from the group?", $"\"{ChatDeviceLabel(m.Id, m.Name)}\" loses its place in \"{g.Name}\" and a new group key is made that it does not get, so it cannot read messages sent after this. The device itself only learns about the removal after it gets a group update (use \"Send the group update\"). Anything it already received, and the old keys it held, stay on that device: Move It cannot delete them from there.", "Remove", "Cancel")) return;
                        ChatGroupDo(() => ChatGroups.RemoveMember(g.Id, m.Id), render);
                    };
                    row.Children.Add(remove); box.Children.Add(row);
                }
                members.Children.Add(new Border { Padding = new Thickness(10), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], Child = box });
            }
            card.Children.Add(members);
        }

        if (mine)
        {
            var add = new Button { Content = "Add a paired device", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
            var fly = new MenuFlyout();
            var candidates = ChatDevices.All().Where(d => d.Approved && !g.Members.Any(m => m.Id == d.Id)).ToList();
            foreach (var d in candidates)
            {
                bool was = g.Revoked.Contains(d.Id);
                var item = new MenuFlyoutItem { Text = (ChatProfiles.NameOf(d)) + "  (" + (d.Platform == "android" ? "Android" : "Windows") + (was ? ", removed earlier" : "") + ")" };
                item.Click += async (_, _) =>
                {
                    if (was && !await Confirm("Add it again?", "This device was removed from the group before. Add it again only if you want it back.", "Add", "Cancel")) return;
                    ChatGroupDo(() => ChatGroups.AddMember(g.Id, d), render);
                };
                fly.Items.Add(item);
            }
            if (candidates.Count == 0) fly.Items.Add(new MenuFlyoutItem { Text = "No other paired device (pair one first)", IsEnabled = false });
            add.Flyout = fly;
            card.Children.Add(add);

            var invPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
            var inv = new Button { Content = "Invite a device to this group (QR)", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
            inv.Click += async (_, _) => await ShowChatInvite(invPanel, render, g.Id);
            card.Children.Add(inv); card.Children.Add(invPanel);

            // a laptop cannot scan a QR: another laptop (or a phone) shows its code ("Join: show my QR") and it is pasted here
            var offerBox = new TextBox { PlaceholderText = "Code of a laptop: moveit://join#…", AcceptsReturn = false };
            var offerStatus = new TextBlock { Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            var offerAdd = new Button { Content = "Add a device by its code", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
            offerAdd.Click += async (_, _) =>
            {
                offerAdd.IsEnabled = false;
                try { await JoinChat(offerBox.Text, offerStatus, render, g.Id); } finally { offerAdd.IsEnabled = true; }
            };
            card.Children.Add(offerBox); card.Children.Add(offerAdd); card.Children.Add(offerStatus);

            // after a change the other devices only know once they get the new signed state
            var syncPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
            var sync = new Button { Content = "Send the group update (QR)", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
            sync.Click += async (_, _) => await ShowGroupSync(syncPanel, g.Id);
            card.Children.Add(sync); card.Children.Add(syncPanel);

            var admins = new CheckBox { Content = "Allow administrators", IsChecked = g.AdminsEnabled };
            admins.Click += (_, _) => ChatGroupDo(() => ChatGroups.SetAdminsEnabled(g.Id, admins.IsChecked == true), render);
            card.Children.Add(admins);

            var row2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var rename = new Button { Content = "Rename", Style = ChatRes("MiButton") };
            rename.Click += async (_, _) =>
            {
                var n = await AskChatText("Group name", g.Name, "My Devices");
                if (!string.IsNullOrWhiteSpace(n)) ChatGroupDo(() => ChatGroups.Rename(g.Id, n), render);
            };
            var rotate = new Button { Content = "Rotate key version", Style = ChatRes("MiButton") };
            rotate.Click += async (_, _) =>
            {
                if (await Confirm("Rotate the key version?", "The group moves to a new key version and you make a new group key. Each device gets it when it connects to this laptop; until then it cannot read new messages. Use it after you lose a device or doubt one. Messages already sent keep their old key.", "Rotate", "Cancel"))
                    ChatGroupDo(() => ChatGroups.RotateKey(g.Id), render);
            };
            var timers = new Button { Content = "Allowed timers", Style = ChatRes("MiButton") };
            timers.Click += async (_, _) =>
            {
                var newMask = await AskChatTimerPolicy(g.TtlMask);
                if (newMask >= 0 && newMask != g.TtlMask) ChatGroupDo(() => ChatGroups.SetTimerPolicy(g.Id, newMask), render);
            };
            row2.Children.Add(rename); row2.Children.Add(rotate); row2.Children.Add(timers); card.Children.Add(row2);
            card.Children.Add(new TextBlock { Text = "Disappearing messages in this group: " + GroupTimerText(g) + " Send the group update afterwards so the other devices apply it.", Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        }

        if (intact && g.Server != null) AddChatHost(card, g, render);

        var del = new Button { Content = "Delete group on this laptop", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        del.Click += async (_, _) =>
        {
            if (!await Confirm("Delete this group?", $"\"{g.Name}\" is deleted from this laptop. The other devices keep their own copy of the group. Paired devices stay paired.", "Delete", "Cancel")) return;
            ChatGroups.Delete(g.Id); openChatGroup = null; render();
        };
        card.Children.Add(del);
    }

    // who hosts this server now, hand hosting over, or take it over (ChatHost.cs)
    void AddChatHost(StackPanel card, ChatGroup g, Action render)
    {
        var me = ChatId.DeviceId();
        var hub = ChatHost.HubOf(g);
        string Name(string id) => id == me ? "this laptop" : ChatDeviceLabel(id, GroupRules.Find(g, id)?.Name ?? "another device");
        void Line(string text) => card.Children.Add(new TextBlock { Text = text, Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
        Line("Server host: " + Name(hub) + (hub == g.OwnerId ? " (the admin)" : ""));
        if (ChatHost.CannotMove(g) is { } why) { Line(why); return; }
        async Task Run(Func<string?> change)
        {
            var err = change();
            if (err != null) await Msg("Server host", err);
            render();
        }
        if (hub == me)
        {
            foreach (var id in ChatFailover.Order(g).Where(x => x != me))
            {
                var b = new Button { Content = "Hand hosting to " + Name(id), Style = ChatRes("MiButton") };
                b.Click += async (_, _) =>
                {
                    if (await Confirm("Hand hosting over?", Name(id) + " becomes the host. Keep Move It open on both devices.", "Hand over", "Cancel")) await Run(() => ChatHost.Handover(g.Id, id));
                };
                card.Children.Add(b);
            }
        }
        else if (ChatFailover.Rank(g, me) >= 0)
        {
            var b = new Button { Content = "Take over hosting", Style = ChatRes("MiButton") };
            b.Click += async (_, _) => await Run(() => ChatHost.TakeOver(g.Id));
            card.Children.Add(b);
        }
        Line("All devices of the server need this version of Move It to follow a change of host.");
    }

    // the owner shows a code (QR). Any device of the group (or one that was removed) that opens it gets the current signed state. 5 minutes.
    async Task ShowGroupSync(StackPanel panel, string groupId)
    {
        panel.Children.Clear();
        var info = new TextBlock { Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap };
        string? link;
        try { link = ChatGroupSync.Host(groupId, _ => DispatcherQueue.TryEnqueue(() => info.Text = "A device received the group update.")); }
        catch (Exception ex) { await Msg("Could not start", ex.Message); return; }
        if (link == null) { await Msg("No network", "Join Wi-Fi, plug in a cable or turn on USB tethering first."); return; }

        panel.Children.Add(new TextBlock { Text = "On the other devices of this group open Local Chat, choose \"Get a group update\" (or scan on a phone) and use this code. It works for 5 minutes. A device that was removed gets it too, so it learns about the removal.", Style = ChatRes("MiBody"), TextWrapping = TextWrapping.Wrap });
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
        var copy = new Button { Content = "Copy code", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += (_, _) => { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(link); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); };
        var stop = new Button { Content = "Stop", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        stop.Click += (_, _) => { ChatGroupSync.Stop(); panel.Children.Clear(); panel.Visibility = Visibility.Collapsed; };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(copy); row.Children.Add(stop); panel.Children.Add(row);
        panel.Visibility = Visibility.Visible;
    }

    // this laptop gets the current signed state from the owner. The result is shown in a message, then the page is drawn again.
    async Task GetGroupUpdate(string code, TextBlock status, Action render)
    {
        status.Visibility = Visibility.Visible; status.Text = "Connecting…";
        string title, text;
        try
        {
            var (result, name) = await ChatGroupSync.Fetch(code, CancellationToken.None);
            title = "Group update";
            text = result switch
            {
                GroupUpdate.Updated => "\"" + name + "\" is up to date now.",
                GroupUpdate.Removed => "You were removed from \"" + name + "\". The copy of this group on this laptop was deleted.",
                _ => "\"" + name + "\" was already up to date."
            };
        }
        catch (Exception ex) { title = "Could not get the update"; text = ex.Message; }
        status.Visibility = Visibility.Collapsed;
        await Msg(title, text);
        render();
    }
}
