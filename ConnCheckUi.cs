using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace MoveIt;

// Settings > Connection and sharing > "Check connections" as a real page (tool page, like "Auto updater for apps"):
// one card per way to connect (Ethernet, Wi-Fi, USB network) with an icon, a coloured status dot (green connected / grey not connected /
// amber limited), the speed as a big number, one plain sentence; then a highlighted "Suggested" card and a "Check again" button.
// Data comes from Connections.Detect() and WiredStatus.Evaluate(): only what Windows reports. Speeds are NOT measured.
// Also here: ConfirmAccent, the confirm dialog whose "yes" button is the blue primary button (used by "Share with a link").
// Written, NOT compiled.
public sealed partial class MainWindow
{
    // ---------- confirm dialog with the accent button on "yes" ----------
    // content may be a plain string or any element. "yes" = blue primary + Enter, "no" = plain button + Escape.
    async Task<bool> ConfirmAccent(string title, object content, string yes, string no)
    {
        if (dialogOpen) return false;
        dialogOpen = true;
        try
        {
            object body = content is string s ? new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 } : content;
            var dlg = new ContentDialog
            {
                Title = title, Content = body,
                PrimaryButtonText = yes, CloseButtonText = no,
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            };
            if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var st) && st is Style accent) dlg.PrimaryButtonStyle = accent;
            return await dlg.ShowAsync() == ContentDialogResult.Primary;   // Escape and the "no" button both return None / Secondary
        }
        finally { dialogOpen = false; }
    }

    // ---------- Check connections ----------
    enum ConnState { Connected, Limited, Off }

    async void Links_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        var stage = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        int run = 0;   // a newer check makes older answers harmless

        async void Check()
        {
            int me = ++run;
            var wait = new StackPanel { Spacing = 14, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 40) };
            wait.Children.Add(new ProgressRing { IsActive = true, Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center });
            wait.Children.Add(Centered("Looking at the network links of this laptop…", "MiCaption"));
            stage.Content = wait;
            List<LinkInfo> links; WiredInfo wired;
            try
            {
                links = await Task.Run(() => Connections.Detect());
                wired = await Task.Run(() => WiredStatus.Evaluate(false, null));
            }
            catch (Exception ex) { if (me == run) stage.Content = ConnMessage("The check could not finish", ex.Message, Check); return; }
            if (me != run) return;
            stage.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = ConnPage(links, wired, Check) };
        }

        await ShowToolPage("Check connections", stage, Check, () => { run++; });
    });

    UIElement ConnMessage(string head, string text, Action again)
    {
        var p = new StackPanel { Spacing = 14, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 24) };
        p.Children.Add(Centered(head, "MiHeading")); p.Children.Add(Centered(text, "MiBody"));
        var b = new Button { Content = "Check again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(b, true); b.Click += (_, _) => again();
        p.Children.Add(b);
        return p;
    }

    static (ConnState State, LinkInfo? Link) PickLink(List<LinkInfo> links, string kind)
    {
        var mine = links.Where(l => l.Kind == kind).ToList();
        var best = mine.Where(l => l.CanCarryTransfer).OrderByDescending(l => l.LinkSpeedBps).FirstOrDefault();
        if (best != null) return (ConnState.Connected, best);
        var up = mine.FirstOrDefault(l => l.Up);   // adapter is on but has no IPv4 address yet
        if (up != null) return (ConnState.Limited, up);
        return (ConnState.Off, mine.FirstOrDefault());
    }

    static string ConnSpeed(LinkInfo? l)
        => l == null || !l.Up || l.LinkSpeedBps <= 0 || l.LinkSpeedBps > 1_000_000_000_000 ? "–" : AppInfo.Fmt(l.LinkSpeedBps / 8.0) + "/s";

    UIElement ConnPage(List<LinkInfo> links, WiredInfo wired, Action again)
    {
        var col = new StackPanel { Spacing = 14, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 24) };
        col.Children.Add(Centered("How this laptop can connect", "MiHeading"));
        var sub = Centered("Windows reports these links. The speed shown is what the link agreed on, it is not measured.", "MiCaption"); sub.Opacity = 0.8; col.Children.Add(sub);

        var eth = PickLink(links, "Ethernet"); var wifi = PickLink(links, "Wi-Fi"); var usb = PickLink(links, "Wired (USB network)");
        // USB: the wired check knows more than the adapter list (device found but no link, driver problem)
        var usbState = usb.State;
        if (usbState == ConnState.Off && wired.State is WiredState.DeviceDetected or WiredState.DriverRequired) usbState = ConnState.Limited;
        string usbLine = usb.State == ConnState.Connected ? "Ready. A USB network cable or adapter is plugged in and Windows gave it a network address."
            : wired.State == WiredState.NoWiredLink ? "No USB network adapter found. An ordinary USB charging cable between two laptops does not create one."
            : wired.Text;

        col.Children.Add(ConnCard("\uE839", "TileGreen", "Ethernet", eth.State, eth.Link, eth.State switch
        {
            ConnState.Connected => "Cable network is ready. This is usually the most stable choice.",
            ConnState.Limited => "The cable is plugged in, but Windows has no network address for it yet.",
            _ => "No network cable is connected."
        }));
        col.Children.Add(ConnCard("\uE701", "TileBlue", "Wi-Fi", wifi.State, wifi.Link, wifi.State switch
        {
            ConnState.Connected => "Connected to a wireless network. Both devices must be on the same network.",
            ConnState.Limited => "Wi-Fi is on, but Windows has no network address yet.",
            _ => "Wi-Fi is off or not connected to a network."
        }));
        col.Children.Add(ConnCard("\uE88E", "TileViolet", "USB network cable", usbState, usb.Link, usbLine));

        if (links.Any(l => l.Kind == "Bluetooth")) { var bt = Centered("Bluetooth was found, but Move It does not send files over Bluetooth.", "MiCaption"); bt.Opacity = 0.75; col.Children.Add(bt); }

        // highlighted suggestion
        var rec = Connections.Recommend(links);
        var recRow = new Grid { ColumnSpacing = 14 };
        recRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); recRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        recRow.Children.Add(ATile(rec == null ? "\uE7BA" : "\uE73E", rec == null ? "TileAmber" : "TileBlue", 44));
        var rt = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        string recName = rec == null ? "" : rec.Kind == "Wired (USB network)" ? "USB network cable" : rec.Kind;
        rt.Children.Add(ATb(rec == null ? "No usable connection found" : "Suggested: " + recName, "MiHeading", 1, true));
        rt.Children.Add(ATb(rec == null ? "Connect to Wi-Fi or plug in a network cable, then check again." : "Windows chooses the network route. Move It does not force an adapter.", "MiCaption", 0.85, true));
        Grid.SetColumn(rt, 1); recRow.Children.Add(rt);
        var recCard = ShareCard(recRow);
        recCard.BorderBrush = (Brush)Application.Current.Resources[rec == null ? "WarnBrush" : "TileBlue"]; recCard.BorderThickness = new Thickness(1.5);
        col.Children.Add(recCard);

        var b = new Button { Content = "Check again", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(b, true); b.Click += (_, _) => again();
        col.Children.Add(b);
        return col;
    }

    // one link: icon tile, name + coloured dot + status word, one plain sentence; the speed as a big number on the right
    Border ConnCard(string glyph, string tile, string title, ConnState state, LinkInfo? link, string explain)
    {
        var dot = state switch { ConnState.Connected => (Brush)Application.Current.Resources["OkBrush"], ConnState.Limited => (Brush)Application.Current.Resources["WarnBrush"], _ => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 156, 163, 175)) };
        string word = state switch { ConnState.Connected => "Connected", ConnState.Limited => "Limited", _ => "Not connected" };
        var g = new Grid { ColumnSpacing = 14 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = ATile(glyph, tile, 44); if (state == ConnState.Off) icon.Opacity = 0.45; g.Children.Add(icon);

        var mid = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = title, Style = Sty("MiSubhead"), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = dot, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = word, Style = Sty("MiCaption"), VerticalAlignment = VerticalAlignment.Center });
        mid.Children.Add(head);
        mid.Children.Add(ATb(explain, "MiCaption", 0.85, true));
        if (link != null && state != ConnState.Off && !string.IsNullOrWhiteSpace(link.Name)) mid.Children.Add(ATb(link.Name + (link.Ip != "" ? "  •  " + link.Ip : ""), "MiCaption", 0.6, false));
        Grid.SetColumn(mid, 1); g.Children.Add(mid);

        var right = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(new TextBlock { Text = state == ConnState.Off ? "–" : ConnSpeed(link), FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, Opacity = state == ConnState.Off ? 0.4 : 1 });
        right.Children.Add(new TextBlock { Text = "link speed", Style = Sty("MiCaption"), HorizontalAlignment = HorizontalAlignment.Right });
        Grid.SetColumn(right, 2); g.Children.Add(right);
        return ShareCard(g);
    }
}
