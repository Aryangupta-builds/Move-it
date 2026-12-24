using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MoveIt;

// Local Chat servers, the screens (Phase 8B): create a Local server, show / reset its join code, and join one.
// They only drive ChatGroups, ServerCodes and ChatServerJoin, and they live inside the pairing card (ChatPairingUi.cs).
// NOT here yet: Global servers (relay) and automatic hosting by co-admins (failover).
public sealed partial class MainWindow
{
    static readonly string[] ServerLifeNames = { "1 hour", "24 hours", "7 days", "Never expires" };   // same order as ServerCodes.LifeOptionsMs
    long serverLifeMs = ServerCodes.DefaultLifeMs;

    static List<ChatGroup> MyServers() => ChatGroups.All().Where(g => g.Server != null && ChatGroups.OwnsIntact(g.Id)).ToList();

    /// the two extra choices on the first step of the card
    void ChatServerChoices(ChatPairFlow f, StackPanel list)
    {
        // two big buttons side by side: the screen fits without a scroll bar
        var two = new Grid { ColumnSpacing = 14 };
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var create = ChatPairBigChoice("\uE710", "Create server", "Start a chat room for your devices.", () => { f.Mode = "server-create"; f.Step = 2; f.Error = ""; ChatPairDraw(); });
        var join = ChatPairBigChoice("\uE716", "Join server", "Enter the code from the admin.", () => { f.Mode = "server-join"; f.Step = 2; f.Error = ""; ChatPairDraw(); });
        Grid.SetColumn(join, 1); two.Children.Add(create); two.Children.Add(join);
        list.Children.Add(two);
        foreach (var g in MyServers())
        {
            var id = g.Id;
            list.Children.Add(ChatPairChoice("\uE713", g.Name, "Your server: join code and joining on or off.", async () => await ChatServerOpen(f, id), "Open"));
        }
    }

    void ChatServerStep2(ChatPairFlow f, StackPanel card)
    {
        if (f.Mode == "server-create")
        {
            card.Children.Add(ChatPairTitle("Create server"));
            card.Children.Add(ChatPairHelp("Give it a name. Keep Move It open, on the same Wi-Fi."));
            var name = new TextBox { PlaceholderText = "Server name", MaxLength = 60, CornerRadius = new CornerRadius(8), MinHeight = 42 };
            AutomationProperties.SetName(name, "Server name");
            name.KeyDown += async (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await ChatServerCreate(f, name.Text); } };
            card.Children.Add(name);
            card.Children.Add(ChatPairButtons(ChatPairSecondary("Back", () => ChatPairBack(f)), ChatPairPrimary("Create", async () => await ChatServerCreate(f, name.Text))));
            return;
        }

        if (f.Mode == "server-join")
        {
            card.Children.Add(ChatPairTitle("Join server"));
            card.Children.Add(ChatPairHelp("Type or paste the join code. Use the same Wi-Fi."));
            var box = new TextBox { PlaceholderText = "XXXX-XXXX-XXXX-XXXX", CornerRadius = new CornerRadius(8), MinHeight = 42 };
            async Task Join()
            {
                var text = box.Text.Trim();
                if (text.StartsWith("moveit://") && !text.StartsWith("moveit://server#")) { f.Mode = "paste"; await ChatPairFromCode(f, text); }   // a device invitation: pair directly
                else await ChatServerJoinNow(f, text);
            }
            AutomationProperties.SetName(box, "Join code or server link");
            box.KeyDown += async (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await Join(); } };
            card.Children.Add(box);
            card.Children.Add(ChatPairButtons(ChatPairSecondary("Back", () => ChatPairBack(f)), ChatPairPrimary("Join", async () => await Join())));
            var more = new StackPanel { Spacing = 8 };
            more.Children.Add(ChatPairSecondary("Show my QR (phone scans it)", async () => await ChatPairHost(f)));
            more.Children.Add(ChatPairSecondary("Show my QR (for a server admin)", async () => await ChatPairOffer(f)));
            card.Children.Add(new Expander { Header = "Other ways to join (QR)", Content = more, HorizontalAlignment = HorizontalAlignment.Stretch });
            return;
        }

        // "server-code": f.Details holds the group ID
        var gid = f.Details;
        var group = ChatGroups.Get(gid);
        var code = ServerCodes.Get(gid);
        if (group == null || code == null) { card.Children.Add(ChatPairHelp("This server is not available.")); card.Children.Add(ChatPairButtons(ChatPairSecondary("Back", () => ChatPairBack(f)))); return; }
        bool usable = ServerCodes.Usable(code, out var why);

        card.Children.Add(ChatPairTitle(group.Name));
        card.Children.Add(ChatPairHelp(!usable
            ? (why == "expired" ? "This code has expired. Make a new one." : why == "used" ? "This code has reached its limit. Make a new one." : "This code was switched off after too many wrong tries. Start it again.")
            : ChatServerJoin.Running ? "Joining is on. Type this code on the other device, or scan the QR." : "Joining is off. Switch it on to let devices join."));
        card.Children.Add(new Border
        {
            Background = ChatPInput, CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 16, 12), HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock { Text = ChatJoinCode.Format(ServerCodes.SecretOf(code)), FontSize = 22, FontFamily = new FontFamily("Consolas"), IsTextSelectionEnabled = true }
        });
        if (usable && f.Qr != null)
        {
            var tile = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), Padding = new Thickness(12), CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center, Child = new Image { Source = f.Qr, Width = 210, Height = 210 } };
            AutomationProperties.SetName(tile, "QR code to join the server");
            card.Children.Add(tile);
        }

        var life = new ComboBox { Header = "A new code stays valid for", HorizontalAlignment = HorizontalAlignment.Center, MinWidth = 180 };
        foreach (var n in ServerLifeNames) life.Items.Add(n);
        life.SelectedIndex = Math.Max(0, Array.IndexOf(ServerCodes.LifeOptionsMs, serverLifeMs));
        life.SelectionChanged += (_, _) => { if (life.SelectedIndex >= 0) serverLifeMs = ServerCodes.LifeOptionsMs[life.SelectedIndex]; };
        card.Children.Add(life);

        card.Children.Add(ChatPairButtons(
            ChatPairSecondary("Copy link", () =>
            {
                if (f.Link.Length == 0) return;
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(f.Link); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            }),
            ChatPairSecondary("New code", async () =>
            {
                try { ServerCodes.Create(gid, serverLifeMs); } catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); return; }
                ChatPairNet.Stop();   // a request made with the old code is cancelled
                await ChatServerShow(f, gid);
            })));

        var toggle = !usable && why == "locked"
            ? ChatPairPrimary("Start again", async () => { try { ServerCodes.Resume(gid); ChatServerListen(); } catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); return; } await ChatServerShow(f, gid); })
            : ChatServerJoin.Running
                ? ChatPairSecondary("Stop joining", () => { ChatServerJoin.Stop(); ChatPairNet.Stop(); ChatPairDraw(); })
                : ChatPairPrimary("Switch joining on", () => { try { ChatServerListen(); } catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); return; } ChatPairDraw(); });
        card.Children.Add(ChatPairButtons(ChatPairSecondary("Close", ChatPairClose), toggle));
        ChatServerInternet(f, card, group);
    }

    /// "Global": members who already joined reach this laptop from other networks, through a relay the admin runs
    void ChatServerInternet(ChatPairFlow f, StackPanel card, ChatGroup group)
    {
        bool global = group.Server?.Mode == GroupRules.ModeGlobal;
        card.Children.Add(ChatPairHelp(global
            ? "Internet access is on. Members who have the latest server details can chat from other networks. New members still join on the same Wi-Fi."
            : "Internet access is off. To switch it on you need your own relay (tools/relay/moveit-relay.js). Members who already joined must then take a group update once."));
        var box = new TextBox { PlaceholderText = "relay.example.com:" + ChatRemote.DefaultRelayPort, Text = group.Server?.Relay ?? "", MaxLength = GroupRules.MaxRelayLength, CornerRadius = new CornerRadius(8), MinHeight = 42 };
        AutomationProperties.SetName(box, "Relay address");
        card.Children.Add(box);
        var status = ChatPairHelp("");

        void Apply(string mode, string relay)
        {
            try { ChatGroups.SetServerMode(group.Id, mode, relay); } catch (Exception ex) { status.Text = Plain.Why(ex); return; }
            ChatPairDraw();
        }

        var buttons = new List<Button>
        {
            ChatPairSecondary("Test relay", async () => { status.Text = "Testing…"; status.Text = await ChatEngine.TestRelay(box.Text.Trim()); }),
            ChatPairSecondary(global ? "Save address" : "Switch internet on", () =>
            {
                var a = box.Text.Trim();
                if (ChatRemote.ParseRelay(a) == null) { status.Text = "Enter an address like relay.example.com:" + ChatRemote.DefaultRelayPort + "."; return; }
                Apply(GroupRules.ModeGlobal, a);
            })
        };
        if (global) buttons.Add(ChatPairSecondary("Switch off", () => Apply(GroupRules.ModeLocal, "")));
        card.Children.Add(ChatPairButtons(buttons.ToArray()));
        card.Children.Add(status);
    }

    async Task ChatServerCreate(ChatPairFlow f, string name)
    {
        if (chatPair != f) return;
        string gid;
        try
        {
            gid = ChatGroups.Create(name, DeviceName, new ServerInfo(GroupRules.ModeLocal, 1, "", new())).Id;
            ServerCodes.Create(gid, serverLifeMs);
            ChatServerListen();
        }
        catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); return; }
        ChatSideSoon();
        await ChatServerShow(f, gid);
    }

    async Task ChatServerOpen(ChatPairFlow f, string gid)
    {
        try { if (ServerCodes.Get(gid) == null) ServerCodes.Create(gid, serverLifeMs); }
        catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); return; }
        await ChatServerShow(f, gid);
    }

    async Task ChatServerShow(ChatPairFlow f, string gid)
    {
        if (chatPair != f) return;
        var code = ServerCodes.Get(gid);
        f.Mode = "server-code"; f.Step = 2; f.Error = ""; f.Details = gid; f.Qr = null;
        f.Link = code == null ? "" : ServerCodes.Link(code, "");
        ChatPairDraw();
        if (f.Link.Length == 0) return;
        var qr = await ChatPairQr(f.Link);
        if (chatPair == f && f.Mode == "server-code" && f.Details == gid) { f.Qr = qr; ChatPairDraw(); }
    }

    /// answers join requests for this laptop's servers; every request still needs the admin's approval
    void ChatServerListen() => ChatServerJoin.Start(DeviceName, ChatServerAsk,
        d => DispatcherQueue.TryEnqueue(() => { try { ChatDevices.Save(d); } catch { } ChatSideSoon(); chatPairRender?.Invoke(); }));

    Task<bool> ChatServerAsk(ChatPairing.Pending p)
    {
        var tcs = new TaskCompletionSource<bool>();
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                for (int i = 0; i < 100 && dialogOpen; i++) await Task.Delay(300);   // another dialog is open: wait for it instead of rejecting
                var g = ChatGroups.Get(p.Request.GroupId);
                var before = g?.Revoked.Contains(p.DeviceId) == true ? "\n\nThis device was removed from the server before." : "";
                tcs.TrySetResult(await Confirm("Let this device join \"" + (g?.Name ?? "?") + "\"?",
                    p.Request.Name + " (" + (p.Request.Platform == "android" ? "Android" : "Windows") + ")\n\nCode: " + p.CheckCode + "\n\nApprove only if the other device shows the same code." + before,
                    "Approve", "Reject"));
            }
            catch { tcs.TrySetResult(false); }
        });
        return tcs.Task;
    }

    async Task ChatServerJoinNow(ChatPairFlow f, string text)
    {
        if (chatPair != f || f.Step != 2) return;
        if (ChatServerJoin.ParseInput(text) == null) { f.Error = "This is not a server code. It looks like XXXX-XXXX-XXXX-XXXX."; ChatPairDraw(); return; }
        f.Step = 3; f.Code = ""; f.Info = "Looking for the server…"; f.Error = ""; ChatPairDraw();
        try
        {
            await ChatServerJoin.Join(text, DeviceName,
                code => DispatcherQueue.TryEnqueue(() => { if (chatPair != f) return; f.Code = code; ChatPairDraw(); }),
                ChatDevices.Save, f.Cts.Token,
                g => DispatcherQueue.TryEnqueue(() => ChatPairDone(f, null, g == null ? "Paired, but the server could not be verified. Ask the admin for a new code." : "You joined the server \"" + g.Name + "\"." + (g.Server?.Mode == GroupRules.ModeGlobal ? " It is also reached over the internet, through the admin's relay " + g.Server.Relay + "." : ""))));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); }
    }
}
