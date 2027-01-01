using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MoveIt;

// Upgrade Phase 1: the "Send Files" page (SendPickPage) in its premium form.
// Only the look changed. The page keeps the existing parts: drag and drop and Ctrl+V (SendReceiveFlow.cs BuildSendPickPage), the file and folder pickers (SpPick),
// the size / file counting (ShareMeasure in ShareLinkUi.cs), the list of chosen paths (spPaths) and the hand-over to the device search (SpFind -> OpenNearby).
// Nothing is measured here that Windows or the existing counting did not report: sizes and file counts come from lsInfo, a folder says "counting files" until it has been counted.
// Written, NOT compiled, NOT tested on real devices.
public sealed partial class MainWindow
{
    Microsoft.UI.Xaml.Shapes.Rectangle? sfZone;                                                     // the dashed drop area, highlighted while something is dragged over it
    readonly Dictionary<string, TextBlock> sfSubs = new(StringComparer.OrdinalIgnoreCase);          // the second line of each row, filled again when a folder has been counted
    TextBlock? sfCount, sfBarText;                                                                  // "3 items, 12 files, 42 MB" above the list and next to the Send action

    static Windows.UI.Color SfGrey(byte alpha) => Windows.UI.Color.FromArgb(alpha, 128, 128, 128);

    // "Photo", "Video", "Audio", "Document", "Archive", "Folder", or the ending in capitals ("PSD file"). From the name only; the file is not opened.
    static string SendKindLabel(string path, bool dir)
    {
        if (dir) return "Folder";
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ShareKind(ext) switch
        {
            "image" => "Photo", "video" => "Video", "audio" => "Audio", "zip" => "Archive", "doc" => "Document",
            _ => ext.Length > 1 ? ext.TrimStart('.').ToUpperInvariant() + " file" : "File",
        };
    }

    string SendRowSub(string path)
    {
        bool dir = Directory.Exists(path);
        var size = ShareSub(path);                       // "Folder, 12 file(s), 4.2 MB" / "Folder, counting files…" / "4.2 MB"
        return dir ? size : SendKindLabel(path, false) + (size.Length > 0 ? "  ·  " + size : "");
    }

    // "2 files, 4.2 MB" for plain files, "3 items, 40 files, 1.1 GB" when a folder is in the list; "…" while a folder is still being counted
    string SendSummaryText()
    {
        long total = 0; int files = 0; bool pending = false;
        foreach (var p in spPaths) { if (lsInfo.TryGetValue(p, out var i)) { total += i.Size; files += i.Count; } else pending = true; }
        if (spPaths.Count == 0) return "";
        string head = files == spPaths.Count && !pending ? $"{files:N0} file{(files == 1 ? "" : "s")}" : $"{spPaths.Count:N0} item{(spPaths.Count == 1 ? "" : "s")}, {files:N0} file{(files == 1 ? "" : "s")}";
        return head + ", " + Fmt(total) + (pending ? " …" : "");
    }

    // called from ShareRefreshInfo when a folder has been counted while this page is open
    void SendFilesRefresh()
    {
        var s = SendSummaryText();
        if (sfCount != null) sfCount.Text = s;
        if (sfBarText != null) sfBarText.Text = s;
        foreach (var kv in sfSubs) kv.Value.Text = SendRowSub(kv.Key);
    }

    void SendZoneHighlight(bool on)
    {
        if (sfZone == null) return;
        var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        sfZone.Stroke = on ? accent : new SolidColorBrush(SfGrey(160));
        sfZone.Fill = new SolidColorBrush(on ? Windows.UI.Color.FromArgb(28, 62, 145, 255) : SfGrey(12));
        sfZone.StrokeThickness = on ? 2 : 1.5;
    }

    // one row: type tile (a real preview for photos and videos), name, "Type · size", remove
    UIElement SendFileRow(string path)
    {
        bool dir = Directory.Exists(path);
        var kind = dir ? "folder" : ShareKind(Path.GetExtension(path).ToLowerInvariant());
        var (glyph, brush) = kind switch
        {
            "folder" => ("\uE8B7", "TileAmber"), "image" => ("\uEB9F", "TilePink"), "video" => ("\uE714", "TileViolet"),
            "audio" => ("\uE8D6", "TileTeal"), "zip" => ("\uE7B8", "TileGreen"), _ => ("\uE8A5", "TileBlue"),
        };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new Grid { Width = 44, Height = 44 };
        tile.Children.Add(ATile(glyph, brush, 44));
        if (kind is "image" or "video")
        {
            var img = new Image { Width = 44, Height = 44, Stretch = Stretch.UniformToFill };
            tile.Children.Add(new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(44 / 3.0), Child = img });
            if (lsThumbs.TryGetValue(path, out var cached)) img.Source = cached; else LoadShareThumb(path, img);
        }
        row.Children.Add(tile);

        var name = Path.GetFileName(path.TrimEnd('\\', '/')); if (name.Length == 0) name = path;
        var tx = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        tx.Children.Add(new TextBlock { Text = name, Style = Sty("MiBody"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
        var sub = new TextBlock { Text = SendRowSub(path), Style = Sty("MiCaption"), Opacity = 0.75, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        sfSubs[path] = sub; tx.Children.Add(sub);
        ToolTipService.SetToolTip(tx, path);
        Grid.SetColumn(tx, 1); row.Children.Add(tx);

        var rm = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Padding = new Thickness(10), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(rm, "Remove from the list"); AName(rm, "Remove " + name);
        rm.Click += (_, _) => { spPaths.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)); RenderSendPick(); };
        Grid.SetColumn(rm, 2); row.Children.Add(rm);

        return new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(10, 8, 4, 8), Background = new SolidColorBrush(SfGrey(16)), Child = row };
    }

    // the drop area. Empty: a large, calm invitation. With files: a slim strip, so the list stays the main thing.
    UIElement SendDropZone(bool compact)
    {
        var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        sfZone = new Microsoft.UI.Xaml.Shapes.Rectangle { Stroke = new SolidColorBrush(SfGrey(160)), Fill = new SolidColorBrush(SfGrey(12)), StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 5, 4 }, RadiusX = 22, RadiusY = 22 };
        var box = new Grid { MinHeight = compact ? 72 : 260 };
        box.Children.Add(sfZone);
        AName(box, "Drop files or folders here");

        FrameworkElement Badge(double size, double icon) => new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(38, 62, 145, 255)),
            Child = new FontIcon { Glyph = "\uE898", FontSize = icon, Foreground = accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };

        if (compact)
        {
            var g = new Grid { ColumnSpacing = 14, Margin = new Thickness(18, 12, 12, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var b = Badge(40, 16); b.VerticalAlignment = VerticalAlignment.Center; g.Children.Add(b);
            var t = ATb("Drop more here, or press Ctrl+V", "MiBody", 0.85, true); t.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(t, 1); g.Children.Add(t);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            btns.Children.Add(ABtn("Add files", async () => await SpPick(false)));
            btns.Children.Add(ABtn("Add a folder", async () => await SpPick(true)));
            Grid.SetColumn(btns, 2); g.Children.Add(btns);
            box.Children.Add(g);
            return box;
        }

        var c = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 28, 20, 28) };
        var big = Badge(72, 28); big.HorizontalAlignment = HorizontalAlignment.Center; c.Children.Add(big);
        var h = ATb("Drop files or folders here", "MiHeading", 1, true); h.HorizontalAlignment = HorizontalAlignment.Center; h.TextAlignment = TextAlignment.Center; c.Children.Add(h);
        var s = ATb("or press Ctrl+V to paste what you copied", "MiCaption", 0.8, true); s.HorizontalAlignment = HorizontalAlignment.Center; s.TextAlignment = TextAlignment.Center; c.Children.Add(s);
        var row = new WrapRow { HSpacing = 10, VSpacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(ABtn("Add files", async () => await SpPick(false), true));
        row.Children.Add(ABtn("Add a folder", async () => await SpPick(true)));
        c.Children.Add(row);
        box.Children.Add(c);
        return box;
    }

    void RenderSendPick()
    {
        int gone = spPaths.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));   // moved or deleted since they were chosen
        if (gone > 0) spNote = $"{gone:N0} item(s) were moved or deleted and were removed from the list.";
        spBody.Children.Clear(); lsRowSub.Clear(); lsSummaryText = null; sfSubs.Clear(); sfCount = null; sfBarText = null;

        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(ATb("Send Files", "MiTitle", 1, true));
        head.Children.Add(ATb("Choose what to send, then pick a device. Your original files are never changed or deleted.", "MiBody", 0.85, true));
        spBody.Children.Add(head);
        if (ShareStatusCard(RenderSendPick) is { } running) spBody.Children.Add(running);
        if (spNote != "") { var n = ATb(spNote, "MiCaption", 1, true); n.Foreground = Res("WarnBrush"); spBody.Children.Add(n); spNote = ""; }

        spBody.Children.Add(SendDropZone(spPaths.Count > 0));

        if (spPaths.Count > 0)
        {
            var fc = new StackPanel { Spacing = 12 };
            var top = new Grid { ColumnSpacing = 12 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tt = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            tt.Children.Add(ATb("Ready to send", "MiSubhead", 1, false));
            sfCount = new TextBlock { Style = Sty("MiCaption"), Opacity = 0.8, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            tt.Children.Add(sfCount);
            top.Children.Add(tt);
            var clear = ABtn("Clear all", () => { spPaths.Clear(); RenderSendPick(); });
            Grid.SetColumn(clear, 1); top.Children.Add(clear);
            fc.Children.Add(top);

            var list = new StackPanel { Spacing = 8 };
            foreach (var path in spPaths.Take(100)) list.Children.Add(SendFileRow(path));
            if (spPaths.Count > 100) list.Children.Add(ATb($"and {spPaths.Count - 100:N0} more item(s), also included", "MiCaption", 0.8, true));
            fc.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = list, MaxHeight = 340, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            spBody.Children.Add(ShareCard(fc));

            // the one action: the summary on the left, "Choose device" on the right
            var bar = new Grid { ColumnSpacing = 16 };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bt = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            bt.Children.Add(ATb("Next: choose the device that receives", "MiCaption", 0.8, true));
            sfBarText = new TextBlock { FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
            bt.Children.Add(sfBarText);
            bar.Children.Add(bt);
            var go = ABtn("Choose device", SpFind, true); go.VerticalAlignment = VerticalAlignment.Center; AName(go, "Choose the device to send to");
            Grid.SetColumn(go, 1); bar.Children.Add(go);
            var barCard = ShareCard(bar); barCard.Padding = new Thickness(20, 14, 20, 14);
            spBody.Children.Add(barCard);
        }
        SendFilesRefresh();
    }
}
