using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// "More": the tool library. Nothing is rebuilt here: every row opens a tool that already exists.
// This ONE list feeds the More page, the first-run step "More than a transfer tool" and the Ctrl+K search.
public sealed partial class MainWindow
{
    sealed record UtilItem(string Glyph, string Title, string Line, string Words, RoutedEventHandler Open, string Note = "");

    /// the tools for this edition
    List<(string head, UtilItem[] items)> UtilCatalog() => UtilCatalogAll()
        .Select(c => (c.head, items: c.items.Where(i => ToolShown(i.Title)).ToArray()))
        .Where(c => c.items.Length > 0).ToList();

    // tools that are left out of the Store edition are not shown at all
    static bool ToolShown(string title) => title switch
    {
        "Auto updater for apps" => StoreEdition.Allows(StoreFeature.AppUpdater),
        "Auto updater for drivers" => StoreEdition.Allows(StoreFeature.DriverScan),
        "Automatic updates" => StoreEdition.Allows(StoreFeature.AutoUpdates),
        "Hibernation" => StoreEdition.Allows(StoreFeature.Hibernation),
        "Windows Firewall" => StoreEdition.Allows(StoreFeature.FirewallRule),
        _ => true
    };

    const string AsksAdmin = "Asks for permission";

    List<(string head, UtilItem[] items)> UtilCatalogAll() => new()
    {
        ("Device & Transfer", new[]
        {
            new UtilItem("\uE898", "Send files", "Send files or move everything to a new device.", "transfer upload share migrate migration", (_, _) => OpenSendIntent()),
            new UtilItem("\uE896", "Receive files", "Wait for files from a phone or laptop.", "download radar connect phone", (_, _) => OpenReceiveRadar()),
        }),
        ("Storage & Files", new[]
        {
            new UtilItem("\uE8B7", "Storage manager", "See what is using your disk space.", "disk space big old files report free up", StorageManager_Click),
            new UtilItem("\uE74D", "Clean junk files", "Review and remove temporary files.", "cleanup cache temp clean pc", JunkClean_Click),
            new UtilItem("\uE838", "Organize a folder", "Sort files into folders, with a preview.", "folder icon sort", FolderTools_Click),
            new UtilItem("\uE8B7", "Organize folder dashboard", "See which folders are kept sorted on each drive.", "organize folders dashboard drives sorted background", OrganizeDash_Click),
        }),
        ("Backup & Sync", new[]
        {
            new UtilItem("\uE78C", "Back up to an external drive", "Copy your folders to a USB drive.", "backup usb", DriveBackup_Click),
            new UtilItem("\uE777", "Restore a backup", "Bring files back from a backup.", "restore recover backup", BackupRestore_Click),
            new UtilItem("\uE895", "Folder Sync", "Keep two folders the same.", "sync", Sync_Click),
            new UtilItem("\uE9D9", "Folder Sync dashboard", "Run or pause saved pairs, see history.", "sync pairs history", SyncDash_Click),
            new UtilItem("\uE968", "Folder Sync with the other laptop", "Sync over the Move It connection.", "sync remote", SyncRemote_Click),
            new UtilItem("\uE73E", "Allow Folder Sync on this laptop", "Let the other laptop sync one folder.", "sync allow", AllowSync_Click),
        }),
        ("Apps & Updates", new[]
        {
            new UtilItem("\uE72C", "Auto updater for apps", "Find and update old apps.", "update apps winget", Gate(StoreFeature.AppUpdater, AppUpdates_Click)),
            new UtilItem("\uE964", "Auto updater for drivers", StoreEdition.IsStore ? "See your drivers and where updates come from." : "Set up device apps step by step.", "update drivers", Gate(StoreFeature.DriverScan, DriverUpdates_Click)),
            new UtilItem("\uE823", "Automatic updates", "Optional. Off until you turn it on.", "schedule auto", Gate(StoreFeature.AutoUpdates, AutoUpdates_Click)),
        }),
        ("Security & System", new[]
        {
            new UtilItem("\uE72E", "Windows Firewall", "Allow Move It on your local network.", "firewall allow network blocked phone cannot connect", Gate(StoreFeature.FirewallRule, FirewallTool_Click), AsksAdmin),
            new UtilItem("\uE839", "Check connections", "See if this laptop can reach other devices.", "network wifi cable test", Links_Click),
            new UtilItem("\uE708", "Hibernation", "See and change hibernation and its file.", "hibernate hiberfil sleep fast startup power", Gate(StoreFeature.Hibernation, Hibernation_Click), AsksAdmin),
            new UtilItem("\uE9D2", "Self-check", "Test that Move It works on this laptop.", "test diagnose", SelfTest_Click),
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

    // More: four large cards, nothing else. Clean junk files and the other tools stay in the catalogue for Ctrl+K.
    // Two cards per row in a wide window, one in a narrow window.
    FrameworkElement BuildUtilitiesPanel()
    {
        var all = UtilCatalog();
        UtilItem[] Of(string head) => all.Where(c => c.head == head).SelectMany(c => c.items).ToArray();
        var cards = new List<(UtilItem item, string tile)>();
        void Tool(string title, string tile)
        {
            var it = Of("Storage & Files").FirstOrDefault(i => i.Title == title);
            if (it != null) cards.Add((it, tile));
        }
        Tool("Storage manager", "TileBlue");
        if (Of("Storage & Files").Any(i => i.Title == "Organize a folder"))
            cards.Add((new UtilItem("\uE8B7", "Organize folders", "See which folders are kept organized on each drive, or sort a new one.", "", OrganizeDash_Click), "TileViolet"));
        if (Of("Backup & Sync").Any(i => i.Title.Contains("Folder Sync")))
            cards.Add((new UtilItem("\uE895", "Folder Sync", "Pair folders and sync them from one dashboard.", "", SyncDash_Click), "TileTeal"));
        if (Of("Apps & Updates").Length > 0)
            cards.Add((new UtilItem("\uE72C", "Apps & Updates", "Outdated apps, drivers and automatic updates.", "", AppsDash_Click), "TileGreen"));

        var grid = new Grid { ColumnSpacing = 18, RowSpacing = 18, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };   // Stretch + MaxWidth: centred, but wide enough for 2 columns (a Center grid shrinks to one card and stays 1 column)
        var buttons = cards.Select(c => MoreCard(c.item, c.tile)).ToList();
        foreach (var b in buttons) grid.Children.Add(b);
        int cols = 0;
        void Layout()
        {
            int want = grid.ActualWidth >= 560 ? 2 : 1;
            if (want == cols) return;
            cols = want;
            grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
            for (int i = 0; i < want; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < (buttons.Count + want - 1) / want; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < buttons.Count; i++) { Grid.SetRow(buttons[i], i / want); Grid.SetColumn(buttons[i], i % want); }
        }
        grid.SizeChanged += (_, _) => Layout();
        grid.Loaded += (_, _) => Layout();
        // the four cards stand in the middle of the page (across and from top to bottom), also in a 16:9 window
        var middle = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        middle.Children.Add(grid); FillToolHeight(middle);
        return middle;
    }

    // soft liquid-glass look for a More card: a light tint of the tile colour, and a thin rim that catches light on ALL four sides
    // (the shared glass rim fades out at the bottom, which made the lower edge look missing)
    static (Brush fill, Brush rim, Brush rimHot) MoreGlass(string tile, bool dark)
    {
        var c = tile switch { "TileViolet" => StepAnim.Violet, "TileTeal" => StepAnim.Cyan, "TileGreen" => StepAnim.Green, _ => StepAnim.Blue };
        Windows.UI.Color A(byte a, Windows.UI.Color k) => Windows.UI.Color.FromArgb(a, k.R, k.G, k.B);
        var white = Windows.UI.Color.FromArgb(255, 255, 255, 255); var ink = Windows.UI.Color.FromArgb(255, 20, 24, 32);
        LinearGradientBrush Diag(params (double at, Windows.UI.Color col)[] stops)
        {
            var g = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
            foreach (var (at, col) in stops) g.GradientStops.Add(new GradientStop { Offset = at, Color = col });
            return g;
        }
        var fill = dark ? Diag((0, A(0x30, c)), (0.55, A(0x16, white)), (1, A(0x22, c))) : Diag((0, A(0x2A, c)), (0.55, A(0xB0, white)), (1, A(0x22, c)));
        var rim = dark ? Diag((0, A(0x70, white)), (0.5, A(0x1E, white)), (1, A(0x58, white))) : Diag((0, A(0xE0, white)), (0.5, A(0x28, ink)), (1, A(0x40, ink)));
        var hot = new SolidColorBrush(A(0xB0, c));
        return (fill, rim, hot);
    }

    Button MoreCard(UtilItem it, string tile)
    {
        // everything on the card is centred: icon, title and the line under it
        var body = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var icon = ATile(it.Glyph, tile, 52); icon.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(icon);
        var title = ATb(it.Title, "MiHeading", 1, true); title.TextAlignment = TextAlignment.Center; title.HorizontalAlignment = HorizontalAlignment.Center;
        var line = ATb(it.Line, "MiCaption", 0.7, true); line.TextAlignment = TextAlignment.Center; line.HorizontalAlignment = HorizontalAlignment.Center; line.MaxWidth = 260;
        body.Children.Add(title); body.Children.Add(line);
        bool dark = ToolBody.ActualTheme != ElementTheme.Light;
        var (fill, rim, hot) = MoreGlass(tile, dark);
        var b = new Button
        {
            Style = (Style)Application.Current.Resources["CardButton"], Content = body,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 168, Padding = new Thickness(22), CornerRadius = new CornerRadius(24),
            Background = fill, BorderBrush = rim, BorderThickness = new Thickness(1.2)
        };
        AutomationProperties.SetName(b, it.Title + ". " + it.Line);
        b.Click += (_, _) => OpenUtil(it.Open);
        return b;
    }
}
