using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// "Apps & Updates": one page with the outdated apps, the driver updates and the automatic-update switches.
// 16:9 layout: Outdated apps (with the real app icons) on the left, Driver updates on the right, and "Automatic updates" folded away under the drivers
// (one click opens its switches). Each list scrolls inside its own card and the buttons stay at the bottom, so nothing is cut off.
// Nothing is installed here: the buttons open the existing updater pages, which keep their ticks, confirmations and permission steps.
public sealed partial class MainWindow
{
    // an icon for a driver row: by its class / name, otherwise a generic device glyph
    static string DriverGlyph(DriverItem d)
    {
        var l = (d.Class + " " + d.Title).ToLowerInvariant();
        if (l.Contains("display") || l.Contains("graphics") || l.Contains("nvidia") || l.Contains("geforce") || l.Contains("radeon")) return "\uE7F4";
        if (l.Contains("bluetooth")) return "\uE702";
        if (l.Contains("audio") || l.Contains("sound") || l.Contains("media")) return "\uE767";
        if (l.Contains("net") || l.Contains("wi-fi") || l.Contains("wireless") || l.Contains("wlan") || l.Contains("ethernet")) return "\uE839";
        return "\uE964";
    }

    async void AppsDash_Click(object s, RoutedEventArgs e)
    {
        if (toolBusy || dialogOpen) return;
        var cts = new CancellationTokenSource(); var ct = cts.Token;

        static TextBlock Text(string t, double opacity = 1) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Opacity = opacity };
        Button Open(string text, RoutedEventHandler open)
        {
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(b);
            b.Click += (_, _) => FromDash(open, AppsDash_Click); return b;
        }
        // a card: title with its icon on top, a list in the middle (the only part that scrolls), the button at the bottom
        (Border card, StackPanel body) ListCard(string heading, string glyph, Windows.UI.Color col, string buttonText, RoutedEventHandler open)
        {
            var g = new Grid { RowSpacing = 12 };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var head = ClnCols(ClnAuto, ClnStar); head.ColumnSpacing = 12;
            head.Children.Add(ClnIcon(glyph, col, 36));
            var ht = new TextBlock { Text = heading, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(ht, 1); head.Children.Add(ht);
            var body = new StackPanel { Spacing = 8 };
            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, Padding = new Thickness(0, 0, 8, 0) };
            var btn = Open(buttonText, open);
            Grid.SetRow(scroll, 1); Grid.SetRow(btn, 2);
            g.Children.Add(head); g.Children.Add(scroll); g.Children.Add(btn);
            var card = new Border { Style = (Style)Application.Current.Resources["SettingCard"], Padding = new Thickness(18, 16, 18, 16), Child = g };
            return (card, body);
        }
        // one list row: icon, name, detail line (both on one line each, trimmed with ...), in a soft rounded panel
        static FrameworkElement ItemRow(UIElement icon, string name, string detail)
        {
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tx = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            tx.Children.Add(new TextBlock { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            tx.Children.Add(new TextBlock { Text = detail, FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis });
            if (icon is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(tx, 1); g.Children.Add(icon); g.Children.Add(tx);
            return SmPanel(g, null, new Thickness(10, 8, 12, 8));
        }

        // ---------- outdated apps (left) ----------
        Func<Task>? scanApps = null; Border? appsCard = null;
        if (StoreEdition.Allows(StoreFeature.AppUpdater))
        {
            var (card, body) = ListCard("Outdated apps", "\uE72C", StepAnim.Blue, "Choose and update apps", AppUpdates_Click);
            appsCard = card;
            scanApps = async () =>
            {
                if (StoreEdition.NeedsAdmin(StoreFeature.AppUpdater)) { body.Children.Add(Text("Checking needs administrator permission. Press the button below.", 0.7)); return; }
                if (!await WingetConsent(askAgain: false)) { body.Children.Add(Text("Apps were not checked. Press the button below to check.", 0.7)); return; }
                if (ct.IsCancellationRequested) return;
                body.Children.Add(Text("Checking apps with winget...", 0.7)); body.Children.Add(new ProgressBar { IsIndeterminate = true });
                try
                {
                    var output = await RunWinget(ct, "upgrade", "--source", "winget", "--accept-source-agreements", "--disable-interactivity");
                    if (ct.IsCancellationRequested) return;
                    var scan = AppUpdateScan.Parse(output);
                    body.Children.Clear();
                    if (scan.Rows.Count > 0)
                    {
                        body.Children.Add(Text($"{scan.Rows.Count} app update(s) available"));
                        foreach (var r in scan.Rows)
                            body.Children.Add(ItemRow(AppIcon(new AppUpd(r.Name, r.Id, r.Version, r.Available)), r.Name, $"{r.Version}  →  {r.Available}"));
                    }
                    else body.Children.Add(Text(scan.Reading == ScanReading.NoUpdates ? "No app updates found." : "The update list could not be read."));
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { body.Children.Clear(); body.Children.Add(Text("Apps could not be checked: " + Plain.Why(ex))); }
            };
        }

        // ---------- driver updates (right, top) ----------
        Func<Task>? scanDrivers = null; Border? driversCard = null;
        if (StoreEdition.Allows(StoreFeature.DriverScan))
        {
            var (card, body) = ListCard("Driver updates", "\uE964", StepAnim.Cyan, "Review drivers", DriverUpdates_Click);
            driversCard = card;
            scanDrivers = async () =>
            {
                if (StoreEdition.NeedsAdmin(StoreFeature.DriverScan)) { body.Children.Add(Text("Checking needs administrator permission. Press the button below.", 0.7)); return; }
                body.Children.Add(Text("Asking Windows Update for newer drivers...", 0.7)); body.Children.Add(new ProgressBar { IsIndeterminate = true });
                try
                {
                    var scan = await DriverEngine.ScanAllAsync(ct);
                    if (ct.IsCancellationRequested) return;
                    body.Children.Clear();
                    if (scan.Disabled) body.Children.Add(Text("Windows is set to leave drivers out of Windows Update."));
                    else if (scan.Offered.Count == 0) body.Children.Add(Text("Windows Update offers no newer driver."));
                    else
                    {
                        body.Children.Add(Text($"{scan.Offered.Count} driver update(s) available"));
                        foreach (var d in scan.Offered)
                            body.Children.Add(ItemRow(ClnIcon(DriverGlyph(d), StepAnim.Cyan, 44), d.Title, $"{d.Maker}  {d.Date}".Trim()));
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { body.Children.Clear(); body.Children.Add(Text("Drivers could not be checked: " + Plain.Why(ex))); }
            };
        }

        // ---------- automatic updates (folded: one click opens the switches) ----------
        Expander? autoBox = null;
        if (StoreEdition.Allows(StoreFeature.AutoUpdates))
        {
            var inner = new StackPanel { Spacing = 6, Padding = new Thickness(0, 4, 0, 4) };
            void Switch(string header, string on, bool value, Action<bool> set)
            {
                var t = new ToggleSwitch { Header = header, OnContent = on, OffContent = "Off", IsOn = value };
                bool reverting = false;
                t.Toggled += async (_, _) =>
                {
                    if (reverting) return;
                    if (t.IsOn && !(await AdminReady(StoreFeature.AutoUpdates) && (!header.Contains("apps") || await WingetConsent(remember: true)))) { reverting = true; t.IsOn = false; reverting = false; return; }
                    set(t.IsOn); SaveSettings(); RefreshAutoSummary();
                };
                inner.Children.Add(t);
            }
            Switch("Update my apps", "On: updated by themselves (winget). This accepts each publisher's package terms", cfg.AutoAppsOn, v => cfg.AutoAppsOn = v);
            Switch("Ask me before updating apps", "On: a notification asks first", cfg.AskUpdatesOn, v => cfg.AskUpdatesOn = v);
            Switch("Update my drivers", "On: drivers are looked for by themselves", cfg.AutoDriversOn, v => cfg.AutoDriversOn = v);
            inner.Children.Add(Open("Schedule and more", AutoUpdates_Click));
            var hd = ClnCols(ClnAuto, ClnStar); hd.ColumnSpacing = 12;
            hd.Children.Add(ClnIcon("\uE823", StepAnim.Green, 32));
            var ht = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            ht.Children.Add(new TextBlock { Text = "Automatic updates", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            ht.Children.Add(new TextBlock { Text = "Optional. Off until you turn it on.", FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(ht, 1); hd.Children.Add(ht);
            autoBox = new Expander { IsExpanded = false, Header = hd, Content = inner, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12) };
        }

        // ---------- the page: apps | drivers + (folded) automatic updates ----------
        var right = new Grid { RowSpacing = 14 };
        right.RowDefinitions.Add(new RowDefinition { Height = driversCard != null ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (driversCard != null) right.Children.Add(driversCard);
        if (autoBox != null) { Grid.SetRow(autoBox, 1); right.Children.Add(autoBox); }

        FrameworkElement content;
        if (appsCard != null) content = TwoColPage(appsCard, right, 1, 1, 96, 1400, 380);
        else content = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 6, 0, 24), Children = { right } };

        await ShowToolPage("Apps & Updates", content, () =>
        {
            ToolBody.MaxWidth = 1400; FitBody(ToolScroll, ToolBody);   // use the full width of a 16:9 window (ShowToolPage starts at 1000)
            _ = scanApps?.Invoke(); _ = scanDrivers?.Invoke();
        }, () => cts.Cancel());
    }
}
