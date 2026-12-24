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
        ("Storage & Organization", new[]
        {
            new UtilItem("\uE8B7", "Storage manager", "See what is using your disk space.", "disk space big old files report free up", StorageManager_Click),
            new UtilItem("\uE74D", "Clean junk files", "Review and remove temporary files.", "cleanup cache temp clean pc", JunkClean_Click),
            new UtilItem("\uE838", "Organize a folder", "Sort files into folders, with a preview.", "folder icon sort", FolderTools_Click),
            new UtilItem("\uEDA2", "Disks and drives", "View disks, shrink or add a drive.", "disk partition shrink volume new drive unallocated", Gate(StoreFeature.DiskInfo, DiskTools_Click), AsksAdmin),
        }),
        ("Backup & Synchronization", new[]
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
        ("Security & Connectivity", new[]
        {
            new UtilItem("\uE72E", "Windows Firewall", "Allow Move It on your local network.", "firewall allow network blocked phone cannot connect", Gate(StoreFeature.FirewallRule, FirewallTool_Click), AsksAdmin),
            new UtilItem("\uE839", "Check connections", "See if this laptop can reach other devices.", "network wifi cable test", Links_Click),
        }),
        ("System", new[]
        {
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

    // More: compact rows grouped by purpose. Two columns of groups in a wide window, one in a narrow window.
    FrameworkElement BuildUtilitiesPanel()
    {
        var groups = UtilCatalog().Select(c => UtilGroup(c.head, c.items)).ToList();
        var left = new StackPanel { Spacing = 16 };
        var right = new StackPanel { Spacing = 16 };
        var grid = new Grid { ColumnSpacing = 16, MaxWidth = 920, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        Grid.SetColumn(right, 1);
        grid.Children.Add(left); grid.Children.Add(right);
        int cols = 0;
        void Layout()
        {
            int want = grid.ActualWidth >= 700 ? 2 : 1;
            if (want == cols) return;
            cols = want;
            left.Children.Clear(); right.Children.Clear();
            grid.ColumnDefinitions[1].Width = want == 2 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            grid.ColumnSpacing = want == 2 ? 16 : 0;
            for (int i = 0; i < groups.Count; i++) (want == 2 && i % 2 == 1 ? right : left).Children.Add(groups[i]);
        }
        grid.SizeChanged += (_, _) => Layout();
        grid.Loaded += (_, _) => Layout();
        return grid;
    }

    FrameworkElement UtilGroup(string head, UtilItem[] items)
    {
        var rows = new StackPanel { Spacing = 2 };
        var title = new TextBlock { Text = head, Style = (Style)Application.Current.Resources["SettingGroupTitle"], Margin = new Thickness(10, 2, 0, 4) };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        rows.Children.Add(title);
        foreach (var it in items) rows.Children.Add(UtilRow(it));
        return new Border { Style = (Style)Application.Current.Resources["SettingCard"], Padding = new Thickness(6), Child = rows };
    }

    Button UtilRow(UtilItem it)
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(ATile(it.Glyph, "TileBlue", 30));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(ATb(it.Title, "MiBody", 1, true));
        text.Children.Add(ATb(it.Note.Length > 0 ? it.Line + " " + it.Note + "." : it.Line, "MiCaption", 0.7, true));
        Grid.SetColumn(text, 1); g.Children.Add(text);
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 11, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(chevron, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Grid.SetColumn(chevron, 2); g.Children.Add(chevron);
        var b = new Button
        {
            Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        AutomationProperties.SetName(b, it.Title + ". " + it.Line + " " + it.Note);
        b.Click += (_, _) => OpenUtil(it.Open);
        return b;
    }
}
