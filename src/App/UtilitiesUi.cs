using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// "More features": the extra tools a plain file-transfer app does not have. Nothing is rebuilt here: every button opens a tool that already exists.
// The same list feeds the first-run step "More than a transfer tool" and the Utilities page.
public sealed partial class MainWindow
{
    sealed record UtilItem(string Glyph, string Title, string Line, string Tile, string C1, string C2, RoutedEventHandler Open);

    /// the tools of More features and of the first-run step; Local Chat is left out while it is turned off in Settings
    List<(string head, UtilItem[] items)> UtilCatalog() => UtilCatalogAll()
        .Select(c => (c.head, items: c.items.Where(i => ToolShown(i.Title)).ToArray()))
        .Where(c => c.items.Length > 0 && (c.head != "Local Chat" || cfg.ChatEnabled)).ToList();

    // tools that are left out of the Store edition are not shown at all
    static bool ToolShown(string title) => title switch
    {
        "Auto updater for apps" => StoreEdition.Allows(StoreFeature.AppUpdater),
        "Auto updater for drivers" => StoreEdition.Allows(StoreFeature.DriverScan),
        "Automatic updates" => StoreEdition.Allows(StoreFeature.AutoUpdates),
        _ => true
    };

    List<(string head, UtilItem[] items)> UtilCatalogAll() => new()
    {
        ("Keep things up to date", new[]
        {
            new UtilItem("\uE895", "Auto updater for apps", "Finds outdated apps on this laptop and updates them with winget.", "TileBlue", "#FF2F80ED", "#FF56CCF2", Gate(StoreFeature.AppUpdater, AppUpdates_Click)),
            new UtilItem("\uE950", "Auto updater for drivers", StoreEdition.IsStore ? "Reads your drivers and shows where newer ones come from." : "Sets up your graphics card, keyboard, mouse and headset apps step by step.", "TileTeal", "#FF11998E", "#FF38EF7D", Gate(StoreFeature.DriverScan, DriverUpdates_Click)),
            new UtilItem("\uE823", "Automatic updates", "Optional. Updates apps and drivers and cleans junk by itself. Off until you turn it on.", "TileViolet", "#FF7A4DFF", "#FFB28DFF", Gate(StoreFeature.AutoUpdates, AutoUpdates_Click)),
        }),
        ("Tidy up", new[]
        {
            new UtilItem("\uE74D", "Clean junk files", "Frees space from temporary files and caches.", "TileAmber", "#FFF59E0B", "#FFFBBF24", JunkClean_Click),
            new UtilItem("\uE8B7", "Storage manager", "Finds big and old files and moves them to the Recycle Bin.", "TileBlue", "#FF2F80ED", "#FF56CCF2", StorageManager_Click),
            new UtilItem("\uE8B7", "Organize a folder", "Sorts files into folders and gives a folder an icon.", "TilePink", "#FFEC4899", "#FFF9A8D4", FolderTools_Click),
        }),
        ("Keep in sync and safe", new[]
        {
            new UtilItem("\uE895", "Folder Sync", "Keeps two folders the same. It only runs when you start it.", "TileTeal", "#FF11998E", "#FF38EF7D", Sync_Click),
            new UtilItem("\uE9D9", "Folder Sync dashboard", "Run, pause or stop your saved pairs and see history.", "TileTeal", "#FF11998E", "#FF38EF7D", SyncDash_Click),
            new UtilItem("\uE968", "Folder Sync with the other laptop", "Sync a folder over the Move It connection.", "TileBlue", "#FF2F80ED", "#FF56CCF2", SyncRemote_Click),
            new UtilItem("\uE73E", "Allow Folder Sync on this laptop", "Let the other laptop sync with one folder here.", "TileGreen", "#FF16A34A", "#FF4ADE80", AllowSync_Click),
            new UtilItem("\uE78C", "Back up to an external drive", "Copies your important folders to a USB drive.", "TileGreen", "#FF16A34A", "#FF4ADE80", DriveBackup_Click),
            new UtilItem("\uE777", "Restore a backup", "Brings files back from an earlier backup.", "TileViolet", "#FF7A4DFF", "#FFB28DFF", BackupRestore_Click),
        }),
        ("Drives and disks", new[]   // after the first 8 tools on purpose: the first-run step shows only those
        {
            new UtilItem("\uEDA2", "Disks and drives", "Shows your disks and drives. Makes a drive smaller or adds a new one, after a preview.", "TileGreen", "#FF16A34A", "#FF4ADE80", Gate(StoreFeature.DiskInfo, DiskTools_Click)),
            new UtilItem("\uE708", "Hibernation", "Shows if hibernation is on and how much space its file takes. Turns it on or off, after a preview.", "TileViolet", "#FF7A4DFF", "#FFB28DFF", Gate(StoreFeature.Hibernation, Hibernation_Click)),
        }),
        ("Connection", new[]
        {
            new UtilItem("\uE72E", "Windows Firewall", "Shows if Windows Firewall lets other devices reach Move It. Allows Move It on your local network, or removes its rules, after a preview.", "TileBlue", "#FF2F80ED", "#FF56CCF2", Gate(StoreFeature.FirewallRule, FirewallTool_Click)),
        }),
        ("Local Chat", new[]   // last on purpose: the first-run step shows only the first 8 tools
        {
            new UtilItem("\uE8BD", "Local Chat", "Private messages and files between your paired Windows and Android devices.", "TileViolet", "#FF7A4DFF", "#FFB28DFF", ChatDevices_Click),
        }),
    };

    // home page: the small More button; the Settings switch hides it
    void UpdateUtilitiesHome()
    {
        UtilLink.Visibility = cfg.ShowUtilities ? Visibility.Visible : Visibility.Collapsed;
    }

    void MarkTransferred()
    {
        autoTries = 0;   // a finished transfer ends the automatic-resume count
        if (cfg.HasTransferred) return;
        cfg.HasTransferred = true; SaveSettings(); UpdateUtilitiesHome();
    }

    void UtilSwitch_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.ShowUtilities = UtilSwitch.IsOn; SaveSettings(); UpdateUtilitiesHome();
    }

    async void Util_Click(object s, RoutedEventArgs e)
    {
        if (toolBusy) return;
        await ShowToolPage("More", BuildUtilitiesPanel());
    }

    // a tool opened from the Utilities page: close this page first (it returns to the page we came from), then start the tool
    void OpenUtil(RoutedEventHandler open)
    {
        CloseToolPage();
        DispatcherQueue.TryEnqueue(() => open(this, null!));
    }

    // More: four wide (16:9) cards in a 2 x 2 grid (one column when the window is narrow); a group opens into its own cards.
    // The whole section sits in the middle of the page, horizontally and vertically; when it is taller than the window the page scrolls.
    FrameworkElement BuildUtilitiesPanel()
    {
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, IsTabStop = false };
        var shell = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        shell.Children.Add(host);
        // vertical centring: the page area below the title is the minimum height of the section
        SizeChangedEventHandler fit = (_, _) =>
        {
            try { shell.MinHeight = Math.Max(0, ToolScroll.ActualHeight - ToolTitle.ActualHeight - 50); } catch { }
        };
        shell.Loaded += (_, _) => { try { ToolScroll.SizeChanged -= fit; ToolScroll.SizeChanged += fit; fit(null!, null!); } catch { } };
        shell.Unloaded += (_, _) => { try { ToolScroll.SizeChanged -= fit; } catch { } };

        var cats = UtilCatalog().OrderBy(c => c.head == "Local Chat" ? 0 : 1).ToList();
        void Home()
        {
            ToolTitle.Text = "More";
            host.Content = CardGrid(cats.Select(c => Poster(c.items[0], c.head, string.Join("\n", c.items.Select(i => i.Title)), () =>
            {
                if (c.items.Length == 1) { OpenUtil(c.items[0].Open); return; }
                ToolTitle.Text = c.head;
                var page = new StackPanel { Spacing = 20, HorizontalAlignment = HorizontalAlignment.Stretch };
                var back = new Button { Content = "All options", Style = (Style)Application.Current.Resources["MiButton"], HorizontalAlignment = HorizontalAlignment.Center };
                back.Click += (_, _) => Home();
                page.Children.Add(CardGrid(c.items.Select(i => Poster(i, i.Title, i.Line, () => OpenUtil(i.Open))).ToList()));
                page.Children.Add(back);
                host.Content = page;
            })).ToList());
        }
        Home();
        return shell;
    }

    const double CardGap = 20, CardTwoColumnsFrom = 640;

    // the cards as a grid with equal spacing: 2 columns, or 1 column below 640 px; every card is exactly 16:9 (an odd last card is centred under the others)
    static FrameworkElement CardGrid(IReadOnlyList<Button> cards)
    {
        var grid = new Grid { ColumnSpacing = CardGap, RowSpacing = CardGap, MaxWidth = 920, HorizontalAlignment = HorizontalAlignment.Stretch, XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Enabled };
        foreach (var c in cards) grid.Children.Add(c);
        int cols = 0; double lastW = 0;
        void Layout()
        {
            double w = grid.ActualWidth;
            if (w < 100 || cards.Count == 0) return;
            int want = w >= CardTwoColumnsFrom ? 2 : 1;
            double colW = (w - (want - 1) * CardGap) / want;
            if (want == cols && Math.Abs(colW - lastW) < 0.5) return;
            if (want != cols)
            {
                cols = want;
                grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
                for (int k = 0; k < cols; k++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int k = 0; k < (cards.Count + cols - 1) / cols; k++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            lastW = colW;
            for (int i = 0; i < cards.Count; i++)
            {
                var c = cards[i];
                bool alone = cols == 2 && i == cards.Count - 1 && cards.Count % 2 == 1;
                Grid.SetRow(c, i / cols); Grid.SetColumn(c, alone ? 0 : i % cols); Grid.SetColumnSpan(c, alone ? 2 : 1);
                c.HorizontalAlignment = alone ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
                c.Width = alone ? colW : double.NaN;
                c.Height = Math.Max(150, colW * 9 / 16);
            }
        }
        grid.SizeChanged += (_, _) => Layout();
        grid.Loaded += (_, _) => Layout();
        return grid;
    }

    // one card: icon tile, title and subtitle as one block in the middle, the same colours as before; hover and keyboard focus show a light ring
    static Button Poster(UtilItem it, string title, string line, Action open)
    {
        var c = Convert.ToUInt32(it.C1[1..], 16);
        Windows.UI.Color Shade(double k) => Windows.UI.Color.FromArgb(255, (byte)(((c >> 16) & 255) * k), (byte)(((c >> 8) & 255) * k), (byte)((c & 255) * k));
        var bg = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        bg.GradientStops.Add(new GradientStop { Color = Shade(0.95), Offset = 0 });
        bg.GradientStops.Add(new GradientStop { Color = Shade(0.35), Offset = 1 });
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var tile = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(14), HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(56, 255, 255, 255)),
            Child = new FontIcon { Glyph = it.Glyph, FontSize = 24, Foreground = white, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        AutomationProperties.SetAccessibilityView(tile, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var text = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 14, 22, 14) };
        text.Children.Add(tile);
        text.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = white, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = line, FontSize = 13, Foreground = white, Opacity = 0.9, TextWrapping = TextWrapping.Wrap, MaxLines = 4, TextTrimming = TextTrimming.CharacterEllipsis });
        var scale = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var ring = new Border
        {
            CornerRadius = new CornerRadius(20), Background = bg, BorderThickness = new Thickness(3), BorderBrush = clear, Child = text,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5), RenderTransform = scale
        };
        var b = new Button
        {
            Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(20), Content = ring, Background = clear,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            UseSystemFocusVisuals = false
        };
        bool hover = false, focus = false;
        void Look()
        {
            ring.BorderBrush = focus ? white : clear;
            scale.ScaleX = scale.ScaleY = hover || focus ? 1.02 : 1;
        }
        b.PointerEntered += (_, _) => { hover = true; Look(); };
        b.PointerExited += (_, _) => { hover = false; Look(); };
        b.GotFocus += (_, _) => { focus = b.FocusState == FocusState.Keyboard; Look(); };   // the ring is for the keyboard; a mouse click does not leave it behind
        b.LostFocus += (_, _) => { focus = false; Look(); };
        AutomationProperties.SetName(b, title + ". " + line);
        b.Click += (_, _) => open();
        return b;
    }
}
