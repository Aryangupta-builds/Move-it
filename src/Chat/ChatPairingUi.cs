using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using QRCoder;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace MoveIt;

// Local Chat pairing as ONE centred card with four steps: 1 Choose, 2 QR / code, 3 Compare, 4 Done.
// It only drives the existing pairing code (ChatPairNet.Host / Join, ChatOffer, ChatPairing): keys, approval and the 6-digit check are unchanged.
// Group invitations keep using ShowChatInvite / JoinChat in ChatDevicesUi.cs.
public sealed partial class MainWindow
{
    sealed class ChatPairFlow
    {
        public int Step = 1;                 // 1 choose, 2 QR / code, 3 compare, 4 done
        public string Mode = "";             // "host" (this laptop shows a QR), "offer" (this laptop shows a QR so a phone adds it), "paste" (a pasted code); "" = nothing started
        public BitmapImage? Qr;
        public string Link = "";
        public string Code = "";             // the 6 digits
        public string Details = "";          // who asks to be added (host side)
        public string Info = "";             // one plain line under the title
        public string Error = "";
        public string Result = "";
        public string? DeviceId;
        public TaskCompletionSource<bool>? Approval;   // set while the owner (this laptop) must approve
        public bool Approved;
        public CancellationTokenSource Cts = new();
        public StackPanel Host = new() { Spacing = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    ChatPairFlow? chatPair;
    Action? chatPairRender;

    void ChatPairStart(Action render)
    {
        ChatPairAbort();
        openChatPeer = null;
        chatPair = new ChatPairFlow();
        chatPairRender = render;
        chatPairAddrOpen = false; chatPairAddrText = "";
        render();
    }

    /// stops whatever the steps started (the invitation, the code, a waiting approval)
    void ChatPairAbort()
    {
        var f = chatPair; chatPair = null;
        if (f == null) return;
        try { f.Cts.Cancel(); } catch { }
        f.Approval?.TrySetResult(false);
        if (f.Mode.Length > 0 && f.Mode is not ("server-create" or "server-code")) { try { ChatPairNet.Stop(); } catch { } try { ChatOffer.Stop(); } catch { } }
    }

    void ChatPairClose() { ChatPairAbort(); chatPairRender?.Invoke(); }

    /// back to step 1 (stops what step 2 started)
    void ChatPairBack(ChatPairFlow f, string error = "")
    {
        if (chatPair != f) return;
        try { f.Cts.Cancel(); } catch { }
        f.Approval?.TrySetResult(false);
        if (f.Mode.Length > 0 && f.Mode is not ("server-create" or "server-code")) { try { ChatPairNet.Stop(); } catch { } try { ChatOffer.Stop(); } catch { } }
        f.Cts = new CancellationTokenSource();
        f.Approval = null; f.Approved = false; f.Mode = ""; f.Step = 1; f.Qr = null; f.Link = ""; f.Code = ""; f.Details = ""; f.Info = ""; f.Error = error;
        ChatPairDraw();
    }

    // safe to call from any thread
    void ChatPairFail(ChatPairFlow f, string message) => DispatcherQueue.TryEnqueue(() => ChatPairBack(f, message));

    void ChatPairDone(ChatPairFlow f, ChatDevice? d, string? message)
    {
        ChatSideSoon();
        if (chatPair != f) { chatPairRender?.Invoke(); return; }   // it was cancelled after the device was approved: just refresh the page
        f.Approval = null; f.Step = 4; f.Error = ""; f.DeviceId = d?.Id;
        f.Result = message ?? (d == null ? "Paired." : "\"" + (ChatProfiles.NameOf(d)) + "\" is now a trusted device. Your messages are end-to-end encrypted.");
        ChatPairDraw();
    }

    // ---------- drawing ----------

    void ChatPairDraw()
    {
        var f = chatPair; if (f == null) return;
        UpdateChatTheme();
        f.Host.Children.Clear();
        var card = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Stretch };
        card.Children.Add(ChatPairSteps(f.Step));

        if (f.Error.Length > 0)
            card.Children.Add(new Border { Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(8), Background = ChatRgb(chatDarkFlag ? "#3A1D22" : "#FDE8E8"),
                Child = new TextBlock { Text = f.Error, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = ChatRgb(chatDarkFlag ? "#FCA5A5" : "#B91C1C") } });

        switch (f.Step)
        {
            case 1: ChatPairStep1(f, card); break;
            case 2: ChatPairStep2(f, card); break;
            case 3: ChatPairStep3(f, card); break;
            default: ChatPairStep4(f, card); break;
        }

        f.Host.Children.Add(new Border
        {
            Padding = new Thickness(24), CornerRadius = new CornerRadius(12), Background = ChatPBar, BorderBrush = ChatPLine, BorderThickness = new Thickness(1), Child = card
        });
        ChatNames(f.Host);
    }

    FrameworkElement ChatPairSteps(int step)
    {
        string[] names = { "Choose", "QR / code", "Compare", "Done" };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8, Margin = new Thickness(0, 0, 0, 4) };
        for (int i = 0; i < 4; i++)
        {
            int n = i + 1;
            bool past = n < step || (step == 4 && n == 4), current = n == step;
            var dot = new Grid { Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center };
            dot.Children.Add(new Ellipse { Width = 26, Height = 26, Fill = (past || current) ? ChatPAccent : ChatPClear, Stroke = (past || current) ? ChatPAccent : ChatPLine, StrokeThickness = 1.5 });
            if (past) dot.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = ChatPWhite, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            else dot.Children.Add(new TextBlock { Text = n.ToString(), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = current ? ChatPWhite : ChatPSub, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            var label = new TextBlock { Text = names[i], FontSize = 12, VerticalAlignment = VerticalAlignment.Center, FontWeight = current ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
            if (!current) label.Foreground = ChatPSub;
            var seg = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            seg.Children.Add(dot); seg.Children.Add(label);
            AutomationProperties.SetName(seg, "Step " + n + " of 4: " + names[i] + (past ? ", done" : current ? ", current" : ""));
            row.Children.Add(seg);
            if (i < 3) row.Children.Add(new Rectangle { Width = 18, Height = 2, RadiusX = 1, RadiusY = 1, Fill = n < step ? ChatPAccent : ChatPLine, VerticalAlignment = VerticalAlignment.Center });
        }
        return row;
    }

    static TextBlock ChatPairTitle(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
        return t;
    }

    static TextBlock ChatPairHelp(string text) =>
        new TextBlock { Text = text, FontSize = 13, Foreground = ChatPSub, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };

    Button ChatPairPrimary(string text, Action click)
    {
        var b = new Button { Content = text, Style = ChatRes("MiPrimaryButton"), MinWidth = 120, Height = 42, CornerRadius = new CornerRadius(21), Padding = new Thickness(22, 0, 22, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    Button ChatPairSecondary(string text, Action click)
    {
        var b = new Button { Content = text, Style = ChatRes("MiButton"), MinWidth = 100, Height = 42, CornerRadius = new CornerRadius(21), Padding = new Thickness(20, 0, 20, 0), Background = ChatPClear, BorderBrush = ChatPLine, BorderThickness = new Thickness(1) };
        b.Click += (_, _) => click();
        return b;
    }

    static StackPanel ChatPairButtons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    /// one clean row: round icon, title, one grey line, and its own button on the right
    FrameworkElement ChatPairChoice(string glyph, string title, string sub, Action click, string action = "Pair")
    {
        var g = new Grid { ColumnSpacing = 14 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new Grid { Width = 44, Height = 44, VerticalAlignment = VerticalAlignment.Center };
        icon.Children.Add(new Ellipse { Width = 44, Height = 44, Fill = ChatPChip });
        icon.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, Foreground = ChatPAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        tx.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        tx.Children.Add(new TextBlock { Text = sub, FontSize = 13, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap });
        var go = new Button { Content = action, Style = ChatRes("MiPrimaryButton"), MinWidth = 84, Height = 36, CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(go, action + ": " + title);
        go.Click += (_, _) => click();
        Grid.SetColumn(icon, 0); Grid.SetColumn(tx, 1); Grid.SetColumn(go, 2);
        g.Children.Add(icon); g.Children.Add(tx); g.Children.Add(go);
        return new Border { Child = g, MinHeight = 72, Padding = new Thickness(14, 10, 14, 10), Background = ChatPInput, BorderBrush = ChatPLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12) };
    }

    /// a big square-ish choice button: icon, title and one short line
    Button ChatPairBigChoice(string glyph, string title, string sub, Action click)
    {
        var icon = new Grid { Width = 52, Height = 52, HorizontalAlignment = HorizontalAlignment.Center };
        icon.Children.Add(new Ellipse { Width = 52, Height = 52, Fill = ChatPChip });
        icon.Children.Add(new FontIcon { Glyph = glyph, FontSize = 22, Foreground = ChatPAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var tx = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        tx.Children.Add(icon);
        tx.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        tx.Children.Add(new TextBlock { Text = sub, FontSize = 13, Foreground = ChatPSub, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var b = new Button
        {
            Content = tx, MinHeight = 150, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(12, 14, 12, 14),
            Background = ChatPInput, BorderBrush = ChatPLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16)
        };
        AutomationProperties.SetName(b, title);
        b.Click += (_, _) => click();
        return b;
    }

    bool chatPairAddrOpen; string chatPairAddrText = "";   // "Connect by address" stays as the person left it when the screen is drawn again

    /// the second way, kept out of the way: paste the moveit:// invitation or code (the same code path as before)
    FrameworkElement ChatPairAddress(ChatPairFlow f)
    {
        var box = new TextBox { PlaceholderText = "moveit://…", AcceptsReturn = false, CornerRadius = new CornerRadius(8), MinHeight = 40, Text = chatPairAddrText };
        AutomationProperties.SetName(box, "Invitation or address");
        box.TextChanged += (_, _) => chatPairAddrText = box.Text;
        Button? go = null;
        async Task Submit() { if (go == null || !go.IsEnabled) return; go.IsEnabled = false; try { await ChatPairFromCode(f, box.Text); } finally { go.IsEnabled = true; } }
        go = ChatPairPrimary("Connect", async () => await Submit());
        go.HorizontalAlignment = HorizontalAlignment.Right;
        box.KeyDown += async (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await Submit(); } };
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(0, 4, 0, 4) };
        body.Children.Add(new TextBlock { Text = "Paste the invitation or code that the other device shows.", FontSize = 13, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(box); body.Children.Add(go);
        var exp = new Expander { Header = "Connect by address", IsExpanded = chatPairAddrOpen, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = body };
        exp.Expanding += (_, _) => chatPairAddrOpen = true;
        exp.Collapsed += (_, _) => chatPairAddrOpen = false;
        return exp;
    }

    void ChatPairStep1(ChatPairFlow f, StackPanel card)
    {
        card.Children.Add(ChatPairTitle("Pair a device"));
        card.Children.Add(ChatPairHelp("Needs Move It Android Companion. Same Wi-Fi, cable or USB tethering."));
        var list = new StackPanel { Spacing = 10 };

        ChatServerChoices(f, list);
        card.Children.Add(list);
        card.Children.Add(ChatPairAddress(f));
        if (!chatPairOnly) card.Children.Add(ChatPairButtons(ChatPairSecondary("Cancel", ChatPairClose)));   // with no paired device there is nothing to go back to
    }

    void ChatPairStep2(ChatPairFlow f, StackPanel card)
    {
        if (f.Mode.StartsWith("server-")) { ChatServerStep2(f, card); return; }
        if (f.Mode == "paste")
        {
            card.Children.Add(ChatPairTitle("Paste the code"));
            card.Children.Add(ChatPairHelp("Copy the invitation or code on the other device and paste it here."));
            var box = new TextBox { PlaceholderText = "moveit://…", AcceptsReturn = false, CornerRadius = new CornerRadius(8), MinHeight = 42 };
            Button? go = null;
            async Task Submit() { if (go == null || !go.IsEnabled) return; go.IsEnabled = false; try { await ChatPairFromCode(f, box.Text); } finally { go.IsEnabled = true; } }
            go = ChatPairPrimary("Continue", async () => await Submit());
            box.KeyDown += async (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await Submit(); } };
            card.Children.Add(box);
            card.Children.Add(ChatPairButtons(ChatPairSecondary("Back", () => ChatPairBack(f)), go));
            return;
        }

        bool offer = f.Mode == "offer";
        card.Children.Add(ChatPairTitle(offer ? "Scan this on the phone" : "Scan this QR"));
        card.Children.Add(ChatPairHelp(offer
            ? "Open Local Chat on the phone, choose \"Join server > Scan QR\" and scan this. It works once, for 5 minutes."
            : "Open Local Chat on the other device and scan this. It works once, for 5 minutes."));
        var tile = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.White), Padding = new Thickness(12), CornerRadius = new CornerRadius(12), BorderBrush = ChatPLine, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, Width = 260, Height = 260 };
        if (f.Qr != null) { tile.Child = new Image { Source = f.Qr, Width = 236, Height = 236 }; AutomationProperties.SetName(tile, "QR code for pairing"); }
        else tile.Child = new ProgressRing { IsActive = true, Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        card.Children.Add(tile);
        var wait = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 10 };
        wait.Children.Add(new ProgressRing { IsActive = true, Width = 18, Height = 18 });
        wait.Children.Add(new TextBlock { Text = f.Qr != null ? "Waiting for the other device…" : "Preparing the code…", FontSize = 13, Foreground = ChatPSub, VerticalAlignment = VerticalAlignment.Center });
        card.Children.Add(wait);
        card.Children.Add(ChatPairButtons(
            ChatPairSecondary("Back", () => ChatPairBack(f)),
            ChatPairSecondary(offer ? "Copy code (for another laptop)" : "Copy invitation", () =>
            {
                if (f.Link.Length == 0) return;
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(f.Link); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            })));
    }

    void ChatPairStep3(ChatPairFlow f, StackPanel card)
    {
        card.Children.Add(ChatPairTitle("Compare the code"));
        bool owner = f.Approval != null;
        card.Children.Add(ChatPairHelp(owner
            ? "Approve only if the other device shows the same code."
            : f.Code.Length > 0 ? "Check that the other device shows this code. Then approve it there." : (f.Info.Length > 0 ? f.Info : "Connecting…")));

        if (f.Code.Length > 0)
        {
            card.Children.Add(new TextBlock { Text = "Verification code", FontSize = 12, Foreground = ChatPSub, HorizontalAlignment = HorizontalAlignment.Center });
            var codeTile = new Border
            {
                Background = ChatPInput, CornerRadius = new CornerRadius(12), Padding = new Thickness(20, 14, 20, 14), HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock { Text = f.Code, FontSize = 40, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 300, FontFamily = new FontFamily("Consolas"), IsTextSelectionEnabled = false }
            };
            AutomationProperties.SetName(codeTile, "Pairing code " + string.Join(" ", f.Code.ToCharArray()));
            card.Children.Add(codeTile);
        }
        else card.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center });

        if (owner && f.Details.Length > 0) card.Children.Add(ChatPairHelp(f.Details));

        if (owner && !f.Approved)
        {
            var reject = ChatPairSecondary("Reject", () => { var t = f.Approval; f.Approval = null; t?.TrySetResult(false); ChatPairBack(f, "You rejected the device. Nothing was added."); });
            var approve = ChatPairPrimary("Approve", () => { f.Approved = true; f.Approval?.TrySetResult(true); ChatPairDraw(); });
            card.Children.Add(ChatPairButtons(reject, approve));
            return;
        }
        if (owner && f.Approved)
        {
            card.Children.Add(ChatPairHelp("Approved. Waiting for the other device to confirm…"));
            card.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center });
        }
        card.Children.Add(ChatPairButtons(ChatPairSecondary("Cancel", ChatPairClose)));
    }

    void ChatPairStep4(ChatPairFlow f, StackPanel card)
    {
        var ok = new Grid { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        ok.Children.Add(new Ellipse { Width = 64, Height = 64, Fill = ChatPAccent });
        ok.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 28, Foreground = ChatPWhite, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetAccessibilityView(ok, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        card.Children.Add(ok);
        card.Children.Add(ChatPairTitle("Paired"));
        card.Children.Add(ChatPairHelp(f.Result));
        var done = ChatPairPrimary("Done", ChatPairClose);
        if (f.DeviceId != null)
        {
            var id = f.DeviceId;
            card.Children.Add(ChatPairButtons(ChatPairSecondary("Done", ChatPairClose), ChatPairPrimary("Open chat", () => { ChatPairAbort(); openChatPeer = id; chatPairRender?.Invoke(); })));
        }
        else card.Children.Add(ChatPairButtons(done));
    }

    // ---------- the three ways to start ----------

    async Task<BitmapImage?> ChatPairQr(string link)
    {
        try
        {
            var png = LogoQr.Png(link, 8);
            var ms = new InMemoryRandomAccessStream(); await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
            var bi = new BitmapImage(); await bi.SetSourceAsync(ms);
            return bi;
        }
        catch { return null; }
    }

    /// the owner (this laptop) must approve each request; the same 6 digits show on both screens
    Func<ChatPairing.Pending, Task<bool>> ChatPairAsk(ChatPairFlow f) => p =>
    {
        var tcs = new TaskCompletionSource<bool>();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (chatPair != f || f.Approval != null) { tcs.TrySetResult(false); return; }
            var grp = p.Request.GroupId.Length == 0 ? "" : "  •  asks to join the group \"" + (ChatGroups.Get(p.Request.GroupId)?.Name ?? "?") + "\"" + (ChatGroups.Get(p.Request.GroupId)?.Revoked.Contains(p.DeviceId) == true ? " (it was removed from this group before)" : "");
            f.Approval = tcs; f.Approved = false; f.Code = p.CheckCode;
            f.Details = p.Request.Name + "  •  " + (p.Request.Platform == "android" ? "Android" : "Windows") + "  •  ID " + p.DeviceId[..Math.Min(12, p.DeviceId.Length)] + grp;
            f.Step = 3; ChatPairDraw();
        });
        return tcs.Task;
    };

    Action<ChatDevice> ChatPairApproved(ChatPairFlow f) => d => DispatcherQueue.TryEnqueue(() => { try { ChatDevices.Save(d); } catch { } ChatPairDone(f, d, null); });

    const string ChatPairNoNetwork = "No network. Join Wi-Fi, plug in a cable or turn on USB tethering first.";
    const string ChatPairIncomplete = "Pairing was not completed. The other device did not confirm, so nothing was added. Try again.";

    /// nobody finished pairing within the 5 minutes the QR lives: stop, say so, and show the first step again (nothing was added)
    async Task ChatPairTimeout(ChatPairFlow f)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(5), f.Cts.Token); }
        catch (OperationCanceledException) { return; }
        DispatcherQueue.TryEnqueue(() =>
        {
            if (chatPair == f && (f.Step == 2 || f.Step == 3) && !f.Approved) ChatPairBack(f, "Timed out. Pairing was not finished in 5 minutes, so nothing was added. Try again.");
        });
    }

    async Task ChatPairHost(ChatPairFlow f)
    {
        f.Mode = "host"; f.Step = 2; f.Error = ""; f.Qr = null; f.Link = ""; ChatPairDraw();
        string? link;
        try { link = ChatPairNet.Host(DeviceName, ChatPairAsk(f), ChatPairApproved(f), () => ChatPairFail(f, ChatPairIncomplete), null); }
        catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); return; }
        if (link == null) { ChatPairFail(f, ChatPairNoNetwork); return; }
        f.Link = link; _ = ChatPairTimeout(f); f.Qr = await ChatPairQr(link);
        if (chatPair == f && f.Step == 2) ChatPairDraw();
    }

    async Task ChatPairOffer(ChatPairFlow f)
    {
        f.Mode = "offer"; f.Step = 2; f.Error = ""; f.Qr = null; f.Link = ""; ChatPairDraw();
        string? link;
        try { link = ChatOffer.Host(invite => DispatcherQueue.TryEnqueue(async () => await ChatPairAccept(f, invite))); }
        catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); return; }
        if (link == null) { ChatPairFail(f, ChatPairNoNetwork); return; }
        f.Link = link; _ = ChatPairTimeout(f); f.Qr = await ChatPairQr(link);
        if (chatPair == f && f.Step == 2) ChatPairDraw();
    }

    // another device scanned the QR and sent its one-time invitation: ask once, then join it (it is the owner; both screens show the same code)
    async Task ChatPairAccept(ChatPairFlow f, string invite)
    {
        if (chatPair != f) return;
        var id = invite.Split('|')[0].Split('.').ElementAtOrDefault(1) ?? "";
        if (!await Confirm("Add this laptop to another device?", "A device whose ID starts with " + id[..Math.Min(12, id.Length)] + " scanned your code and wants to add this laptop. Continue only if you just scanned it with your own phone or laptop.", "Continue", "Cancel"))
        { ChatPairBack(f); return; }
        await ChatPairJoin(f, invite);
    }

    async Task ChatPairJoin(ChatPairFlow f, string invite)
    {
        if (chatPair != f) return;
        f.Step = 3; f.Code = ""; f.Info = "Connecting…"; f.Error = ""; ChatPairDraw();
        try
        {
            var dev = await ChatPairNet.Join(invite, DeviceName,
                code => DispatcherQueue.TryEnqueue(() => { if (chatPair != f) return; f.Code = code; ChatPairDraw(); }),
                ChatDevices.Save, f.Cts.Token,
                g => DispatcherQueue.TryEnqueue(() => ChatPairDone(f, null, g == null ? "Paired, but the group could not be verified. Ask the owner for a new invitation." : "Paired. You joined the group \"" + g.Name + "\".")));
            if (!invite.Contains("pair#2.")) DispatcherQueue.TryEnqueue(() => ChatPairDone(f, dev, null));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); }
    }

    async Task ChatPairFromCode(ChatPairFlow f, string text)
    {
        var link = (text ?? "").Trim();
        if (link.Length == 0) { f.Error = "Paste the invitation or code first."; ChatPairDraw(); return; }
        if (link.StartsWith("moveit://sync#")) { f.Error = "This is a group update code. Use \"Get a group update\" in the Groups part."; ChatPairDraw(); return; }
        f.Error = "";
        if (link.StartsWith("moveit://join#"))   // the other device shows a "Join" code: this laptop is the owner and sends its own invitation
        {
            f.Step = 3; f.Code = ""; f.Info = "Connecting…"; ChatPairDraw();
            try
            {
                var mine = ChatPairNet.Host(DeviceName, ChatPairAsk(f), ChatPairApproved(f), () => ChatPairFail(f, ChatPairIncomplete), null);
                if (mine == null) { ChatPairFail(f, ChatPairNoNetwork); return; }
                await ChatOffer.Push(link, mine, f.Cts.Token);
                if (chatPair == f && f.Step == 3 && f.Approval == null) { f.Info = "Sent. When the other device shows a code, compare it with the one here and approve."; ChatPairDraw(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ChatPairFail(f, Plain.Why(ex)); }
            return;
        }
        await ChatPairJoin(f, link);
    }
}
