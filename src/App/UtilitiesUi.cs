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
            new UtilItem("\uEDA2", "Disks and drives", "View disks, shrink or add a drive.", "disk partition shrink volume new drive unallocated", Gate(StoreFeature.DiskInfo, DiskTools_Click), AsksAdmin),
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

    // More: one glass surface per purpose, compact rows inside. Two row columns in a wide window, one in a narrow window.
    // Send / Receive (Home) and Security & System (Settings) stay in the catalogue for Ctrl+K but are not repeated on this page.
    FrameworkElement BuildUtilitiesPanel()
    {
        var page = new StackPanel { Spacing = 8, MaxWidth = 920, HorizontalAlignment = HorizontalAlignment.Stretch };
        page.Children.Add(ATb("Storage, sync and update tools for this laptop.", "MiCaption", 0.75, true));
        var search = new TextBox { PlaceholderText = "Search tools", MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(search, "Search tools");
        page.Children.Add(search);
        var empty = ATb("No tool matches your search.", "MiCaption", 0.75, true);
        empty.Visibility = Visibility.Collapsed; empty.Margin = new Thickness(12, 8, 0, 0);
        var filters = new List<Func<string, UtilItem?>>();
        var all = UtilCatalog();
        UtilItem[] Of(string head) => all.Where(c => c.head == head).SelectMany(c => c.items).ToArray();
        var storage = Of("Storage & Files");
        if (storage.Length > 0) page.Children.Add(UtilGroup("Storage & Organization", storage, filters));
        var hubs = new List<UtilItem>();
        void Hub(string glyph, string title, string line, UtilItem[] items)
        {
            if (items.Length == 0) return;   // nothing allowed in this edition
            var words = string.Join(" ", items.Select(i => i.Title + " " + i.Words));
            hubs.Add(new UtilItem(glyph, title, line, words, (_, _) => _ = ShowHub(title, items)));
        }
        Hub("\uE895", "Folder Sync", "Pairs, history and the other laptop.", Of("Backup & Sync").Where(i => i.Title.Contains("Folder Sync")).ToArray());
        Hub("\uE72C", "Apps & Updates", "App, driver and automatic updates.", Of("Apps & Updates"));
        if (hubs.Count > 0) page.Children.Add(UtilGroup("Sync & Updates", hubs.ToArray(), filters));
        page.Children.Add(empty);
        UtilItem? first = null;
        search.TextChanged += (_, _) =>
        {
            var q = search.Text.Trim();
            first = null;
            foreach (var f in filters) { var hit = f(q); first ??= hit; }
            empty.Visibility = first == null ? Visibility.Visible : Visibility.Collapsed;
        };
        search.KeyDown += (_, e) =>   // Enter opens the first match
        {
            if (e.Key != Windows.System.VirtualKey.Enter || search.Text.Trim().Length == 0 || first == null) return;
            e.Handled = true; OpenUtil(first.Open);
        };
        page.ChildrenTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection { new Microsoft.UI.Xaml.Media.Animation.EntranceThemeTransition { FromVerticalOffset = 8, IsStaggeringEnabled = false } };
        return page;
    }

    // one page for all the actions of one feature; each row opens the existing tool
    Task ShowHub(string title, UtilItem[] items)
    {
        var page = new StackPanel { Spacing = 8, MaxWidth = 920, HorizontalAlignment = HorizontalAlignment.Stretch };
        var rows = items.Select(it => new UtilItem(it.Glyph, it.Title, it.Line, it.Words, async (_, _) =>
        {
            var origin = current;
            it.Open(this, null!);
            do await Task.Delay(400); while (toolBusy || dialogOpen || current == ToolPage);
            if (current == origin) await ShowHub(title, items);   // back to this list, unless the person went somewhere else
        }, it.Note)).ToArray();
        foreach (var section in rows.GroupBy(r => HubSection(r.Title))) page.Children.Add(UtilGroup(section.Key, section.ToArray(), new()));
        return ShowToolPage(title, page);
    }

    static string HubSection(string tool) => tool switch
    {
        "Folder Sync" or "Folder Sync dashboard" => "Sync pairs, status and history",
        "Folder Sync with the other laptop" or "Allow Folder Sync on this laptop" => "Other laptop",
        "Auto updater for apps" => "Application updates",
        "Auto updater for drivers" => "Driver updates",
        _ => "Automatic update settings"
    };

    FrameworkElement UtilGroup(string head, UtilItem[] items, List<Func<string, UtilItem?>> filters)
    {
        var title = new TextBlock { Text = head, Style = (Style)Application.Current.Resources["SettingGroupTitle"], Margin = new Thickness(12, 8, 0, 6) };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var rows = new Grid { ColumnSpacing = 4, RowSpacing = 2 };
        var buttons = items.Select(UtilRow).ToList();
        foreach (var b in buttons) rows.Children.Add(b);
        var shown = buttons;
        int cols = 0;
        void Layout()
        {
            int want = rows.ActualWidth >= 640 ? 2 : 1;
            if (want == cols) return;
            cols = want;
            rows.ColumnDefinitions.Clear(); rows.RowDefinitions.Clear();
            for (int i = 0; i < want; i++) rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < (shown.Count + want - 1) / want; i++) rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < shown.Count; i++) { Grid.SetRow(shown[i], i / want); Grid.SetColumn(shown[i], i % want); }
        }
        rows.SizeChanged += (_, _) => Layout();
        rows.Loaded += (_, _) => Layout();
        var group = new StackPanel();
        group.Children.Add(title);
        var glass = new Border { Style = (Style)Application.Current.Resources["MiGlassGroup"], Child = rows, Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 8) };
        group.Children.Add(glass);
        filters.Add(q =>
        {
            var match = items.Select(i => q.Length == 0 || (i.Title + " " + i.Line + " " + i.Words).Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
            for (int i = 0; i < buttons.Count; i++) buttons[i].Visibility = match[i] ? Visibility.Visible : Visibility.Collapsed;
            shown = buttons.Where((_, i) => match[i]).ToList();
            group.Visibility = shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            cols = 0; Layout();
            return items.Where((_, i) => match[i]).FirstOrDefault();
        });
        return group;
    }

    Button UtilRow(UtilItem it)
    {
        var g = new Grid { ColumnSpacing = 12 };
        foreach (var w in new[] { new GridLength(20), new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var icon = new FontIcon { Glyph = it.Glyph, FontSize = 16, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        g.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(ATb(it.Title, "MiBody", 1, true));
        text.Children.Add(ATb(it.Line, "MiCaption", 0.65, true));
        Grid.SetColumn(text, 1); g.Children.Add(text);
        if (it.Note.Length > 0)
        {
            var status = ATb("Needs permission", "MiCaption", 0.6, false);
            status.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(status, 2); g.Children.Add(status);
        }
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 10, Opacity = 0.4, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(chevron, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Grid.SetColumn(chevron, 3); g.Children.Add(chevron);
        var b = new Button
        {
            Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 56,
            Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        AutomationProperties.SetName(b, it.Title + ". " + it.Line + " " + it.Note);
        b.Click += (_, _) => OpenUtil(it.Open);
        return b;
    }
}
