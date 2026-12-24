using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace MoveIt;

// Ctrl+K (or the Search pill on Home): type to filter every tool and page, Up / Down, Enter, Esc.
public sealed partial class MainWindow
{
    bool paletteOpen;

    async void Palette_Accel(KeyboardAccelerator a, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        await ShowPalette();
    }

    async void Palette_Click(object s, RoutedEventArgs e) => await ShowPalette();

    // one row of the search: round coloured icon, title, one short line. "words" are extra things a person might type.
    sealed record PaletteItem(string Glyph, string Tile, string Title, string Caption, string Words, Action Open);

    List<PaletteItem> PaletteEntries()
    {
        var list = new List<PaletteItem>();
        void Add(string glyph, string tile, string title, string caption, string words, RoutedEventHandler open) => list.Add(new(glyph, tile, title, caption, words, () => open(this, null!)));
        list.Add(new("\uE898", "TileBlue", "Send", "Send files or move everything to a new device", "transfer upload share migrate", () => OpenSendIntent()));
        list.Add(new("\uE896", "TileGreen", "Receive", "Wait for files from a phone or laptop", "download radar", () => OpenReceiveRadar()));
        if (cfg.ChatEnabled)
            foreach (var chat in new[] { "Local Chat", "Web Chat" }   /* Global Chat is hidden */)
            {
                var c = chat;
                list.Add(new(c == "Local Chat" ? "\uE8BD" : "\uE71B", c == "Local Chat" ? "TileBlue" : "TileViolet", c, c == "Local Chat" ? "Paired devices on this Wi-Fi" : "Any browser, temporary", "chat message talk", () => { _ = OpenChat(c); }));
            }
        Add("\uE74D", "TileGreen", "Clean junk files", "Free space from temporary files and caches", "cleanup cache temp", JunkClean_Click);
        Add("\uE8B7", "TileBlue", "Storage manager", "See what fills your disk", "disk space big old files report", StorageManager_Click);
        Add("\uEDA2", "TileGreen", "Disks and drives", "See your disks, make a drive smaller, add a new drive", "disk partition shrink volume new drive unallocated", DiskTools_Click);
        if (StoreEdition.Allows(StoreFeature.Hibernation)) Add("\uE708", "TileViolet", "Hibernation", "See and change hibernation and its file", "hibernate hiberfil sleep fast startup power", Hibernation_Click);
        if (StoreEdition.Allows(StoreFeature.FirewallRule)) Add("\uE72E", "TileBlue", "Windows Firewall", "Allow Move It on your local network or remove its rules", "firewall allow network blocked phone cannot connect", FirewallTool_Click);
        Add("\uE8B7", "TileViolet", "Organize a folder", "Sort files into folders, give a folder an icon", "folder icon sort", FolderTools_Click);
        Add("\uE895", "TileBlue", "Folder Sync", "Keep a folder the same on two laptops", "sync", Sync_Click);
        Add("\uE8DE", "TileGreen", "Back up to an external drive", "Copy your files to a USB drive", "backup usb", DriveBackup_Click);
        Add("\uE777", "TileAmber", "Restore a backup", "Bring files back from a backup", "restore recover", BackupRestore_Click);
        if (StoreEdition.Allows(StoreFeature.AppUpdater)) Add("\uE72C", "TileBlue", "Auto updater for apps", "Update the apps on this laptop", "update apps winget", AppUpdates_Click);
        if (StoreEdition.Allows(StoreFeature.DriverScan)) Add("\uE964", "TileViolet", "Auto updater for drivers", "Update the drivers on this laptop", "update drivers", DriverUpdates_Click);
        if (StoreEdition.Allows(StoreFeature.AutoUpdates)) Add("\uE121", "TileGreen", "Automatic updates", "Choose what updates by itself", "schedule auto", AutoUpdates_Click);
        Add("\uE839", "TileBlue", "Check connections", "See if this laptop can reach other devices", "network wifi cable test", Links_Click);
        Add("\uE9D9", "TileAmber", "Self-check", "Test that Move It works on this laptop", "test diagnose", SelfTest_Click);
        Add("\uE713", "TileViolet", "Settings", "Name, theme, branding, chat and more", "preferences options branding", OpenSettings_Click);
        Add("\uE81C", "TileBlue", "Transfer History", "Past transfers on this laptop", "history log", OpenHistory_Click);
        return list;
    }

    // never over a dialog, a running transfer or a running tool
    bool PaletteBlocked() => toolBusy || Sending || rxReceiving || current == SetupPage
        || VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).Count > 0;

    async Task ShowPalette()
    {
        if (paletteOpen || PaletteBlocked()) return;
        paletteOpen = true;
        Action? chosen = null;
        try
        {
            var all = PaletteEntries();
            var shown = all;
            var box = new TextBox { PlaceholderText = "Search tools and pages", FontSize = 16, MinHeight = 44, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(22) };
            AutomationProperties.SetName(box, "Search tools and pages");
            var rows = new StackPanel { Spacing = 6 };
            var scroll = new ScrollViewer { Content = rows, Height = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled };
            AutomationProperties.SetName(scroll, "Matching tools and pages");
            var hint = new TextBlock { Text = "Up and Down to move   Enter to open   Esc to close", Style = Sty("MiCaption"), Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center };
            var panel = new StackPanel { Spacing = 12, MinWidth = 460 };
            panel.Children.Add(box); panel.Children.Add(scroll); panel.Children.Add(hint);
            var dialog = new MiDialog { XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = panel, CloseButtonText = "", DefaultButton = ContentDialogButton.None, CornerRadius = new CornerRadius(24) };
            dialog.Resources["ContentDialogMaxWidth"] = 560.0;
            int sel = 0;

            void Paint()
            {
                rows.Children.Clear();
                if (shown.Count == 0) { rows.Children.Add(ATb("No results. Try another word.", "MiBody", 0.8, true)); return; }
                for (int i = 0; i < shown.Count; i++)
                {
                    int idx = i; var it = shown[i];
                    var g = new Grid { ColumnSpacing = 14 };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.Children.Add(ATile(it.Glyph, it.Tile, 40));
                    var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
                    tx.Children.Add(ATb(it.Title, "MiSubhead", 1, false));
                    var cap = ATb(it.Caption, "MiCaption", 0.8, false); cap.TextWrapping = TextWrapping.Wrap; cap.MaxWidth = 380; tx.Children.Add(cap);
                    Grid.SetColumn(tx, 1); g.Children.Add(tx);
                    var b = new Button { Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(16), IsTabStop = false,
                        Background = idx == sel ? new SolidColorBrush(Windows.UI.Color.FromArgb(40, 120, 150, 255)) : new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
                    AutomationProperties.SetName(b, it.Title + ". " + it.Caption);
                    b.Click += (_, _) => Pick(idx);
                    rows.Children.Add(b);
                }
            }
            void Filter()
            {
                var words = SearchText.Words(box.Text);
                shown = box.Text.Trim().Length == 0 ? all
                    : HelpFor(box.Text).Take(3).Select(h => new PaletteItem("\uE897", "TileAmber", h.Question, h.Answer, "", h.Open))
                        .Concat(words.Length == 0 ? Enumerable.Empty<PaletteItem>() : all.Where(x => SearchText.Matches(words, x.Title + " " + x.Caption + " " + x.Words))).ToList();
                sel = 0; Paint();
            }
            void Pick(int i)
            {
                if (i < 0 || i >= shown.Count) return;
                chosen = shown[i].Open;
                dialog.Hide();
            }
            box.TextChanged += (_, _) => Filter();
            box.PreviewKeyDown += (_, k) =>
            {
                if (k.Key == VirtualKey.Enter) { k.Handled = true; Pick(sel); return; }
                int step = k.Key == VirtualKey.Down ? 1 : k.Key == VirtualKey.Up ? -1 : 0;
                if (step == 0 || shown.Count == 0) return;
                k.Handled = true;
                sel = (sel + step + shown.Count) % shown.Count; Paint();
                if (rows.Children[sel] is FrameworkElement fe) fe.StartBringIntoView();
            };
            // a left or right click outside the search box closes it (a ContentDialog does not do this by itself)
            var outside = new Microsoft.UI.Xaml.Input.PointerEventHandler((_, ev) =>
            {
                var at = ev.GetCurrentPoint(panel).Position;
                if (at.X < -24 || at.Y < -24 || at.X > panel.ActualWidth + 24 || at.Y > panel.ActualHeight + 24) dialog.Hide();
            });
            var hooked = new List<UIElement>();
            dialog.Opened += (_, _) =>
            {
                box.Focus(FocusState.Programmatic);
                foreach (var pop in VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot))
                    if (pop.Child is UIElement el) { el.AddHandler(UIElement.PointerPressedEvent, outside, true); hooked.Add(el); }
            };
            dialog.Closed += (_, _) => { foreach (var el in hooked) el.RemoveHandler(UIElement.PointerPressedEvent, outside); };
            Filter();
            await dialog.ShowAsync();
        }
        finally { paletteOpen = false; }
        if (chosen == null || toolBusy || Sending || rxReceiving) return;

        // leave the present page the same way Back does, so its own cleanup runs
        for (int i = 0; i < 4 && current != HomePage; i++)
        {
            if (current == SettingsPage || current == HistoryPage) ShowPage(HomePage);
            else await GoBackAsync();
        }
        if (current != HomePage) return;
        var run = chosen;
        DispatcherQueue.TryEnqueue(() => run());   // after the closed page has finished its own clean-up
    }
}
