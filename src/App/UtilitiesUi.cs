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
        UtilCard.Visibility = Visibility.Collapsed;   // replaced by the small More button
        UtilLink.Visibility = cfg.ShowUtilities ? Visibility.Visible : Visibility.Collapsed;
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
        await ShowToolPage("More", BuildUtilitiesPanel());
    }

    // a tool opened from the Utilities page: close this page first (it returns to the page we came from), then start the tool
    void OpenUtil(RoutedEventHandler open)
    {
        CloseToolPage();
        DispatcherQueue.TryEnqueue(() => open(this, null!));
    }

    // More: four tall (9:16) posters; a group opens into its own posters
    FrameworkElement BuildUtilitiesPanel()
    {
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var cats = UtilCatalog().OrderBy(c => c.head == "Local Chat" ? 0 : 1).ToList();
        void Home()
        {
            ToolTitle.Text = "More";
            host.Content = PosterRow(cats.Select(c => Poster(c.items[0], c.head, string.Join("\n", c.items.Select(i => i.Title)), () =>
            {
                if (c.items.Length == 1) { OpenUtil(c.items[0].Open); return; }
                ToolTitle.Text = c.head;
                var page = new StackPanel { Spacing = 16 };
                var back = new Button { Content = "All options", Style = (Style)Application.Current.Resources["MiButton"], HorizontalAlignment = HorizontalAlignment.Center };
                back.Click += (_, _) => Home();
                page.Children.Add(PosterRow(c.items.Select(i => Poster(i, i.Title, i.Line, () => OpenUtil(i.Open)))));
                page.Children.Add(back);
                host.Content = page;
            })));
        }
        Home();
        return host;
    }

    // one row that shrinks to fit a narrow window
    static FrameworkElement PosterRow(IEnumerable<Button> posters)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        foreach (var p in posters) row.Children.Add(p);
        return new Viewbox { Child = row, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center };
    }

    static Button Poster(UtilItem it, string title, string line, Action open)
    {
        var c = Convert.ToUInt32(it.C1[1..], 16);
        Windows.UI.Color Shade(double k) => Windows.UI.Color.FromArgb(255, (byte)(((c >> 16) & 255) * k), (byte)(((c >> 8) & 255) * k), (byte)((c & 255) * k));
        var bg = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        bg.GradientStops.Add(new GradientStop { Color = Shade(0.95), Offset = 0 });
        bg.GradientStops.Add(new GradientStop { Color = Shade(0.35), Offset = 1 });
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var grid = new Grid { Padding = new Thickness(20) };
        grid.Children.Add(new FontIcon { Glyph = it.Glyph, FontSize = 72, Foreground = white, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 48, 0, 0) });
        var text = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom };
        text.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = white, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock { Text = line, FontSize = 13, Foreground = white, Opacity = 0.9, TextWrapping = TextWrapping.Wrap });
        grid.Children.Add(text);
        var b = new Button { Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(20), Content = new Border { Width = 225, Height = 400, CornerRadius = new CornerRadius(20), Background = bg, Child = grid } };
        AutomationProperties.SetName(b, title + ". " + line);
        b.Click += (_, _) => open();
        return b;
    }
}
