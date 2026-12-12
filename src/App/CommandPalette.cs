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

    List<(string title, Action open)> PaletteEntries()
    {
        var list = new List<(string, Action)>();
        void Add(string title, RoutedEventHandler open) => list.Add((title, () => open(this, null!)));
        if (cfg.ChatEnabled)
            foreach (var chat in new[] { "Local Chat", "Web Chat" }   /* Global Chat is hidden */)
                list.Add((chat, () => { _ = OpenChat(chat); }));
        Add("Clean junk files", JunkClean_Click);
        Add("Storage manager", StorageManager_Click);
        Add("Organize a folder", FolderTools_Click);
        Add("Folder Sync", Sync_Click);
        Add("Back up to an external drive", DriveBackup_Click);
        Add("Restore a backup", BackupRestore_Click);
        Add("Auto updater for apps", AppUpdates_Click);
        Add("Auto updater for drivers", DriverUpdates_Click);
        Add("Automatic updates", AutoUpdates_Click);
        Add("Check connections", Links_Click);
        Add("Self-check", SelfTest_Click);
        Add("Settings", OpenSettings_Click);
        Add("Transfer History", OpenHistory_Click);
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
            var box = new TextBox { PlaceholderText = "Search tools and pages" };
            AutomationProperties.SetName(box, "Search tools and pages");
            var list = new ListView { IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.Single, Height = 320 };
            AutomationProperties.SetName(list, "Matching tools and pages");
            var panel = new StackPanel { Spacing = 8, MinWidth = 320 };
            panel.Children.Add(box); panel.Children.Add(list);
            var dialog = new ContentDialog { XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = panel, CloseButtonText = "Close" };

            void Filter()
            {
                shown = all.Where(x => x.title.Contains(box.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                list.ItemsSource = shown.Select(x => x.title).ToList();
                list.SelectedIndex = shown.Count > 0 ? 0 : -1;
            }
            void Pick(int i)
            {
                if (i < 0 || i >= shown.Count) return;
                chosen = shown[i].open;
                dialog.Hide();
            }
            box.TextChanged += (_, _) => Filter();
            box.PreviewKeyDown += (_, k) =>
            {
                if (k.Key == VirtualKey.Enter) { k.Handled = true; Pick(list.SelectedIndex); return; }
                int step = k.Key == VirtualKey.Down ? 1 : k.Key == VirtualKey.Up ? -1 : 0;
                if (step == 0 || shown.Count == 0) return;
                k.Handled = true;
                list.SelectedIndex = (list.SelectedIndex + step + shown.Count) % shown.Count;
                list.ScrollIntoView(list.SelectedItem);
            };
            list.ItemClick += (_, c) => Pick(shown.FindIndex(x => x.title == (string)c.ClickedItem));
            dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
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
