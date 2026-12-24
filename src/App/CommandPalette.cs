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
        // the tools come from the same list as the More page (UtilitiesUi.cs)
        foreach (var t in UtilCatalog().SelectMany(g => g.items))
            Add(t.Glyph, "TileBlue", t.Title, t.Line, t.Words, t.Open);
        Add("\uE713", "TileViolet", "Settings", "Name, theme, branding and more", "preferences options branding", OpenSettings_Click);
        Add("\uE81C", "TileBlue", "Transfer History", "Past transfers on this laptop", "history log", OpenHistory_Click);
        return list;
    }

    // never over a dialog, a running transfer or a running tool
    bool PaletteBlocked() => toolBusy || Sending || rxReceiving || current == SetupPage
        || VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).Count > 0;

    static readonly List<string> recentSearches = new();   // kept only until Move It closes

    async Task ShowPalette()
    {
        if (paletteOpen || PaletteBlocked()) return;
        paletteOpen = true;
        Action? chosen = null;
        try
        {
            RefreshSettingsUi();   // the inline controls must start from the real state
            var actions = SearchActions();
            var context = SearchContext();
            var features = PaletteEntries();   // the tool list: one place for names, icons and how to open them
            var docs = features.Select((f, n) => new SearchDoc("f" + n, SearchGroup.Feature, f.Title, f.Caption, f.Words, "f" + n))
                .Concat(SearchKnowledge.All.Where(d => actions.ContainsKey(d.ActionId) || d.Group == SearchGroup.Setting)).ToList();
            var shown = new List<(PaletteItem Item, string Group, string ActionId)>();
            var box = new TextBox { PlaceholderText = "Search or ask, for example: make it dark", FontSize = 16, MinHeight = 44, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(22) };
            AutomationProperties.SetName(box, "Search Move It");
            var rows = new StackPanel { Spacing = 4 };
            var scroll = new ScrollViewer { Content = rows, Height = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
            AutomationProperties.SetName(scroll, "Search results");
            var hint = new TextBlock { Text = "Up and Down to move   Enter to open   Esc to close", Style = Sty("MiCaption"), Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center };
            var panel = new StackPanel { Spacing = 12, MinWidth = 460 };
            panel.Children.Add(box); panel.Children.Add(scroll); panel.Children.Add(hint);
            var dialog = new MiDialog { XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = panel, CloseButtonText = "", DefaultButton = ContentDialogButton.None, CornerRadius = new CornerRadius(24) };
            dialog.Resources["ContentDialogMaxWidth"] = 560.0;
            int sel = 0;
            var buttons = new List<Button>();
            void ThemeChanged() => DispatcherQueue.TryEnqueue(() => dialog.RequestedTheme = RootGrid.ActualTheme);

            void Highlight()
            {
                for (int i = 0; i < buttons.Count; i++)
                    buttons[i].Background = new SolidColorBrush(i == sel ? Windows.UI.Color.FromArgb(40, 120, 150, 255) : Microsoft.UI.Colors.Transparent);
            }
            void Paint()
            {
                rows.Children.Clear(); buttons.Clear();
                if (shown.Count == 0) { rows.Children.Add(ATb("Nothing found. Try one or two words, such as backup, firewall or dark.", "MiBody", 0.8, true)); return; }
                string group = "";
                for (int i = 0; i < shown.Count; i++)
                {
                    int idx = i; var it = shown[i].Item;
                    if (shown[i].Group != group) { group = shown[i].Group; var head = ATb(group, "MiCaption", 0.7, false); head.Margin = new Thickness(8, 6, 0, 0); rows.Children.Add(head); }
                    var g = new Grid { ColumnSpacing = 14 };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.Children.Add(ATile(it.Glyph, it.Tile, 36));
                    var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
                    tx.Children.Add(ATb(it.Title, "MiSubhead", 1, true));
                    var cap = ATb(it.Caption, "MiCaption", 0.8, true); cap.MaxWidth = 330; tx.Children.Add(cap);
                    Grid.SetColumn(tx, 1); g.Children.Add(tx);
                    var b = new Button { Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(0), IsTabStop = false };
                    AutomationProperties.SetName(b, it.Title + ". " + it.Caption);
                    b.Click += (_, _) => Pick(idx);
                    buttons.Add(b);
                    var line = new Grid { ColumnSpacing = 8 };
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    line.Children.Add(b);
                    if (SearchInline(shown[i].ActionId, ThemeChanged) is { } inline) { Grid.SetColumn(inline, 1); line.Children.Add(inline); }
                    rows.Children.Add(line);
                }
                Highlight();
            }
            void Filter()
            {
                var text = box.Text.Trim();
                shown = new();
                if (text.Length == 0)
                {
                    foreach (var r in recentSearches) shown.Add((new PaletteItem("\uE81C", "TileBlue", r, "Search again", "", () => { }), "Recent searches", "recent"));
                    foreach (var f in features) shown.Add((f, "Features", ""));
                }
                else
                    foreach (var d in SearchEngine.Rank(text, docs, context))
                    {
                        if (d.Group == SearchGroup.Feature) { shown.Add((features[int.Parse(d.Id[1..])], "Features", "")); continue; }
                        var (glyph, tile, name) = d.Group switch
                        {
                            SearchGroup.Action => ("\uE768", "TileGreen", "Actions"),
                            SearchGroup.Setting => ("\uE713", "TileViolet", "Settings"),
                            SearchGroup.Help => ("\uE897", "TileAmber", "Help & FAQ"),
                            _ => ("\uE7BA", "TileAmber", "Troubleshooting"),
                        };
                        Action open = actions.TryGetValue(d.ActionId, out var run) ? run : () => OpenSettings_Click(this, null!);
                        shown.Add((new PaletteItem(glyph, tile, d.Title, d.Caption, "", open), name, d.ActionId));
                    }
                sel = 0; Paint(); scroll.ChangeView(null, 0, null, true);
            }
            void Pick(int i)
            {
                if (i < 0 || i >= shown.Count) return;
                if (shown[i].ActionId == "recent") { box.Text = shown[i].Item.Title; box.Select(box.Text.Length, 0); return; }
                var typed = box.Text.Trim();
                if (typed.Length > 1) { recentSearches.Remove(typed); recentSearches.Insert(0, typed); if (recentSearches.Count > 4) recentSearches.RemoveAt(4); }
                chosen = shown[i].Item.Open;
                dialog.Hide();
            }
            box.TextChanged += (_, _) => Filter();
            box.PreviewKeyDown += (_, k) =>
            {
                if (k.Key == VirtualKey.Enter) { k.Handled = true; Pick(sel); return; }
                int step = k.Key == VirtualKey.Down ? 1 : k.Key == VirtualKey.Up ? -1 : 0;
                if (step == 0 || shown.Count == 0) return;
                k.Handled = true;
                sel = (sel + step + shown.Count) % shown.Count; Highlight();
                buttons[sel].StartBringIntoView();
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
