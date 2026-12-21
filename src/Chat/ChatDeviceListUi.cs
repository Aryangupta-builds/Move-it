using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace MoveIt;

// "Devices & groups" page: two tabs (Devices | Groups), clean rows with avatar, name, platform chip, status dot and a "..." menu.
// Uses the shared avatar / colour helpers of ChatWhatsUi.cs. The Groups tab is AddChatGroups in ChatGroupsUi.cs.
public sealed partial class MainWindow
{
    string chatTab = "devices";   // "devices" | "groups"

    /// the two tabs as a rounded segmented control, each with its count
    void AddChatTabs(StackPanel root, Action render, int devices, int groups)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Button Tab(string key, string label, int n)
        {
            bool on = chatTab == key;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = on ? ChatPWhite : ChatPSub });
            content.Children.Add(new TextBlock { Text = n.ToString(), FontSize = 12, Foreground = on ? ChatPWhite : ChatPSub, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button
            {
                Content = content, MinWidth = 110, Height = 36, Padding = new Thickness(16, 0, 16, 0), CornerRadius = new CornerRadius(18),
                Background = on ? ChatPAccent : ChatPClear, BorderThickness = new Thickness(0)
            };
            AutomationProperties.SetName(b, label + ", " + n + (on ? ", selected" : ""));
            b.Click += (_, _) => { if (chatTab == key) return; chatTab = key; render(); };
            return b;
        }
        row.Children.Add(Tab("devices", "Devices", devices));
        row.Children.Add(Tab("groups", "Groups", groups));
        root.Children.Add(new Border { Background = ChatPChip, CornerRadius = new CornerRadius(20), Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left, Child = row });
    }

    /// small rounded "Android" / "Windows" label
    static FrameworkElement ChatPlatformChip(string platform) => new Border
    {
        Background = ChatPChip, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 2), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = platform == "android" ? "Android" : "Windows", FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = ChatPSub }
    };

    /// a friendly empty list: round icon, title, one explanation, optional primary button
    static FrameworkElement ChatEmptyState(string glyph, string title, string text, string? action = null, Action? click = null)
    {
        var p = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(24, 32, 24, 32) };
        var icon = new Grid { Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Center };
        icon.Children.Add(new Ellipse { Width = 72, Height = 72, Fill = ChatPChip });
        icon.Children.Add(new FontIcon { Glyph = glyph, FontSize = 30, Foreground = ChatPAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        p.Children.Add(icon);
        p.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center });
        p.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = ChatPSub, MaxWidth = 420, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
        if (action != null && click != null)
        {
            var b = new Button { Content = action, Style = ChatRes("MiPrimaryButton"), Height = 42, CornerRadius = new CornerRadius(21), Padding = new Thickness(22, 0, 22, 0), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            b.Click += (_, _) => click();
            p.Children.Add(b);
        }
        return new Border { Background = ChatPBar, BorderBrush = ChatPLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Child = p };
    }

    void AddChatDeviceList(StackPanel root, Action render)
    {
        var devices = ChatDevices.All().Where(d => d.Approved).OrderBy(d => (ChatProfiles.NameOf(d)), StringComparer.CurrentCultureIgnoreCase).ToList();
        if (devices.Count == 0)
        {
            root.Children.Add(ChatEmptyState("\uE716", "No paired devices yet",
                "Pair a phone, tablet or another laptop to start chatting. Messages stay on your own network and are end-to-end encrypted.",
                "Pair new device", () => ChatPairStart(render)));
            return;
        }

        foreach (var d in devices)
        {
            var label = ChatProfiles.NameOf(d);
            var card = new StackPanel { Spacing = 10 };
            var head = new Grid { ColumnSpacing = 12 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var avatar = ChatAvatar(label, 46, false, ChatEngine.IsOnline(d.Id), d.Platform, d.Id);

            var tx = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            tx.Children.Add(new TextBlock { Text = label, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            status.Children.Add(ChatPlatformChip(d.Platform));
            var presence = new TextBlock { Text = ChatShortPresence(d.Id), Tag = "short", FontSize = 12, Foreground = ChatPSub, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(presence, ChatPresenceText(d.Id));
            chatPresenceLabels[d.Id] = presence;   // follows the connection live
            status.Children.Add(presence);
            tx.Children.Add(status);
            tx.Children.Add(new TextBlock { Text = (ChatProfiles.NameOf(d) != d.Name ? d.Name + "  •  " : "") + "ID " + d.Id[..Math.Min(12, d.Id.Length)] + "  •  Paired " + DateTimeOffset.FromUnixTimeMilliseconds(d.LastSeen).LocalDateTime.ToString("g"), FontSize = 11, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap });
            tx.Children.Add(new TextBlock { Text = ChatSecurityText(d), FontSize = 11, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            bool isOpen = openChatPeer == d.Id;
            var msg = new Button { Content = isOpen ? "Close" : "Messages", Style = ChatRes("MiPrimaryButton"), Height = 36, CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 0, 16, 0) };
            AutomationProperties.SetName(msg, (isOpen ? "Close messages with " : "Messages with ") + label);
            msg.Click += (_, _) => { openChatPeer = isOpen ? null : d.Id; render(); };
            actions.Children.Add(msg);
            if (ChatRemote.Enabled) actions.Children.Add(ChatUseGlobalButton(d, render));   // Global is on: one tap makes this chat use it

            var more = ChatIconButton("\uE712", "More actions for " + label, () => { }, 36);
            var fly = new MenuFlyout();
            void Item(string text, Func<Task> act, bool danger = false)
            {
                var mi = new MenuFlyoutItem { Text = text };
                if (danger) mi.Foreground = ChatRgb("#EF4444");
                mi.Click += async (_, _) => { try { await act(); } catch (Exception ex) { await Msg("Chat", ex.Message); } };
                fly.Items.Add(mi);
            }
            Item(isOpen ? "Close messages" : "Messages", () => { openChatPeer = isOpen ? null : d.Id; render(); return Task.CompletedTask; });
            Item("Rename (nickname)", async () => { await RenameChatDevice(d); render(); });
            Item("Verify this device", async () => { await ShowSafetyNumber(d); render(); });
            fly.Items.Add(new MenuFlyoutSeparator());
            Item("Remove device", async () => await ChatRemoveDevice(d, render), danger: true);
            more.Flyout = fly;
            actions.Children.Add(more);

            Grid.SetColumn(avatar, 0); Grid.SetColumn(tx, 1); Grid.SetColumn(actions, 2);
            head.Children.Add(avatar); head.Children.Add(tx); head.Children.Add(actions);
            card.Children.Add(head);
            if (isOpen) AddChatConversation(card, d, render);   // narrow window: the conversation opens inside the row
            root.Children.Add(new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(12), Background = ChatPBar, BorderBrush = ChatPLine, BorderThickness = new Thickness(1), Child = card });
        }
    }

    /// Remove device (Phase 5): says what is deleted, asks first, then deletes exactly that
    async Task ChatRemoveDevice(ChatDevice d, Action render)
    {
        var inGroups = ChatGroups.OwnedWith(d.Id);
        var who = ChatProfiles.NameOf(d);
        var groups = inGroups.Count == 0 ? "" : $"\n\u2022 It is removed from {inGroups.Count} of your groups, and their key version goes up.";
        if (!await Confirm("Remove this device?",
            $"\"{who}\" is removed from this laptop.\n\nDeleted from this laptop:\n\u2022 The pairing: it can no longer connect or be trusted for chat.\n\u2022 Your chat with it: all messages, waiting one-view pictures and file bubbles.{groups}\n\nNot deleted: files you already saved, and the chat on \"{who}\" itself. You can pair again later with a new invitation.",
            "Remove", "Cancel")) return;
        ChatGroups.RevokeEverywhere(d.Id);
        ChatDevices.Remove(d.Id); ChatProfiles.ForgetPeer(d.Id); ChatSafety.Forget(d.Id); ChatRelaySecret.Forget(d.Id); ChatReadMarks.Forget(d.Id); ChatEngine.Disconnect(d.Id);   // its chat session ends with it
        try { foreach (var m in ChatOneViewFiles.List(d.Id)) ChatOneViewFiles.Delete(d.Id, m.Id); } catch { }
        ChatStore.Forget(d.Id); ChatForgetFiles(d.Id);
        if (openChatPeer == d.Id) openChatPeer = null;
        render(); chatSideRender?.Invoke();
    }
}
