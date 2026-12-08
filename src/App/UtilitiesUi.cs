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

    List<(string head, UtilItem[] items)> UtilCatalog() => new()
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
        ("Set up this laptop", new[]
        {
            new UtilItem("\uE771", "Apply desktop look", "Adds the shortcuts and wallpaper that came from your old laptop.", "TileBlue", "#FF0EA5E9", "#FF7DD3FC", DesktopLookApply_Click),
            new UtilItem("\uE7A7", "Undo desktop look", "Removes what Apply desktop look added and brings the old wallpaper back.", "TileAmber", "#FFF59E0B", "#FFFBBF24", DesktopLookUndo_Click),
        }),
        ("Keep in sync and safe", new[]
        {
            new UtilItem("\uE895", "Folder Sync", "Keeps two folders the same. It only runs when you start it.", "TileTeal", "#FF11998E", "#FF38EF7D", Sync_Click),
            new UtilItem("\uE78C", "Back up to an external drive", "Copies your important folders to a USB drive.", "TileGreen", "#FF16A34A", "#FF4ADE80", DriveBackup_Click),
            new UtilItem("\uE777", "Restore a backup", "Brings files back from an earlier backup.", "TileViolet", "#FF7A4DFF", "#FFB28DFF", BackupRestore_Click),
        }),
    };

    // home page: the big card until the first finished transfer, then a small link; the Settings switch hides both
    void UpdateUtilitiesHome()
    {
        UtilCard.Visibility = cfg.ShowUtilities && !cfg.HasTransferred ? Visibility.Visible : Visibility.Collapsed;
        UtilLink.Visibility = cfg.ShowUtilities && cfg.HasTransferred ? Visibility.Visible : Visibility.Collapsed;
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
        foreach (var (head, items) in UtilCatalog())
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
                AutomationProperties.SetName(btn, it.Title + ". " + it.Line);
                btn.Click += (_, _) => OpenUtil(it.Open);
                Grid.SetRow(btn, i / 2); Grid.SetColumn(btn, i % 2); grid.Children.Add(btn);
            }
            root.Children.Add(grid);
        }
        return root;
    }
}
