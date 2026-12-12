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
    List<(string head, UtilItem[] items)> UtilCatalog() => UtilCatalogAll().Where(c => c.head != "Local Chat" || cfg.ChatEnabled).ToList();

    List<(string head, UtilItem[] items)> UtilCatalogAll() => new()
    {
        ("Keep things up to date", new[]
        {
            new UtilItem("\uE895", "Auto updater for apps", "Finds outdated apps on this laptop and updates them with winget.", "TileBlue", "#FF2F80ED", "#FF56CCF2", AppUpdates_Click),
            new UtilItem("\uE950", "Auto updater for drivers", "Sets up your graphics card, keyboard, mouse and headset apps step by step.", "TileTeal", "#FF11998E", "#FF38EF7D", DriverUpdates_Click),
            new UtilItem("\uE823", "Automatic updates", "Optional. Updates apps and drivers and cleans junk by itself. Off until you turn it on.", "TileViolet", "#FF7A4DFF", "#FFB28DFF", AutoUpdates_Click),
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
            new UtilItem("\uE78C", "Back up to an external drive", "Copies your important folders to a USB drive.", "TileGreen", "#FF16A34A", "#FF4ADE80", DriveBackup_Click),
            new UtilItem("\uE777", "Restore a backup", "Brings files back from an earlier backup.", "TileViolet", "#FF7A4DFF", "#FFB28DFF", BackupRestore_Click),
        }),
        ("Local Chat", new[]   // last on purpose: the first-run step shows only the first 8 tools
        {
            new UtilItem("\uE8BD", "Local Chat", "Private messages and files between your paired Windows and Android devices.", "TileViolet", "#FF7A4DFF", "#FFB28DFF", ChatDevices_Click),
        }),
    };

    // home page: the big card until the first finished transfer, then a small link; the Settings switch hides both
    void UpdateUtilitiesHome()
    {
        UtilCard.Visibility = cfg.ShowUtilities && !cfg.HasTransferred ? Visibility.Visible : Visibility.Collapsed;
        UtilLink.Visibility = cfg.ShowUtilities && cfg.HasTransferred ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(UtilCard, "More features: " + (cfg.ChatEnabled ? "Local Chat, " : "") + "updater, organizer, cleaner, sync and more");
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
        await ShowToolPage("Utilities", new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = BuildUtilitiesPanel() });
    }

    // a tool opened from the Utilities page: close this page first (it returns to the page we came from), then start the tool
    void OpenUtil(RoutedEventHandler open)
    {
        CloseToolPage();
        DispatcherQueue.TryEnqueue(() => open(this, null!));
    }

    FrameworkElement BuildUtilitiesPanel()
    {
        var root = new StackPanel { Spacing = 14, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Center };
        root.Children.Add(new TextBlock { Text = "These are extra tools that a normal file-transfer app does not have.", Style = (Style)Application.Current.Resources["MiBody"], Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        foreach (var (head, items) in UtilCatalog().OrderBy(c => c.head == "Local Chat" ? 0 : 1))   // Chat first here; it stays last in the list for the first-run step
        {
            root.Children.Add(new TextBlock { Text = head, Style = (Style)Application.Current.Resources["MiSubhead"], Margin = new Thickness(0, 8, 0, 0) });
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < items.Length; i++)
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var it = items[i];
                var sp = new StackPanel { Spacing = 8 };
                sp.Children.Add(new Border
                {
                    Width = 44, Height = 44, CornerRadius = new CornerRadius(13), HorizontalAlignment = HorizontalAlignment.Left,
                    Background = (Brush)Application.Current.Resources[it.Tile],
                    Child = new FontIcon { Glyph = it.Glyph, FontSize = 20, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) }
                });
                sp.Children.Add(new TextBlock { Text = it.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                sp.Children.Add(new TextBlock { Text = it.Line, Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap });
                var btn = new Button
                {
                    Style = (Style)Application.Current.Resources["CardButton"], HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 130, Content = sp
                };
                bool beta = it.Title == "Local Chat";   // still under development: a BETA pill sits in the top corner of its button
                AutomationProperties.SetName(btn, it.Title + (beta ? " (beta)" : "") + ". " + it.Line);
                btn.Click += (_, _) => OpenUtil(it.Open);
                Grid.SetRow(btn, i / 2); Grid.SetColumn(btn, i % 2); grid.Children.Add(btn);
                if (beta)
                {
                    var pill = ChatBetaBadge();
                    pill.HorizontalAlignment = HorizontalAlignment.Right; pill.VerticalAlignment = VerticalAlignment.Top; pill.Margin = new Thickness(0, 10, 10, 0);
                    pill.IsHitTestVisible = false;   // a click on the pill still opens the tool
                    AutomationProperties.SetAccessibilityView(pill, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);   // the button's own name already says "beta"
                    Grid.SetRow(pill, i / 2); Grid.SetColumn(pill, i % 2); grid.Children.Add(pill);
                }
            }
            root.Children.Add(grid);
        }
        return root;
    }
}
