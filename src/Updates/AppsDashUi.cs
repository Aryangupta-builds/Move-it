using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// "Apps & Updates": one page with the outdated apps, the driver updates and the automatic-update switches.
// Nothing is installed here: the buttons open the existing updater pages, which keep their ticks, confirmations and permission steps.
public sealed partial class MainWindow
{
    async void AppsDash_Click(object s, RoutedEventArgs e)
    {
        if (toolBusy || dialogOpen) return;
        var cts = new CancellationTokenSource(); var ct = cts.Token;
        var page = new StackPanel { Spacing = 14, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0, 6, 0, 24) };

        static TextBlock Text(string t, double opacity = 1) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Opacity = opacity };
        StackPanel Card(string heading)
        {
            var sp = new StackPanel { Spacing = 10 };
            sp.Children.Add(new TextBlock { Text = heading, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            page.Children.Add(new Border { Style = (Style)Application.Current.Resources["SettingCard"], Padding = new Thickness(18, 16, 18, 16), Child = sp });
            return sp;
        }
        Button Open(string text, RoutedEventHandler open)
        {
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(b);
            b.Click += (_, _) => FromDash(open, AppsDash_Click); return b;
        }
        void Rows(StackPanel host, IEnumerable<(string name, string detail)> rows)
        {
            var list = new StackPanel { Spacing = 8 };
            foreach (var (name, detail) in rows)
            {
                var r = new StackPanel();
                r.Children.Add(Text(name)); r.Children.Add(Text(detail, 0.65));
                list.Children.Add(r);
            }
            host.Children.Add(new ScrollViewer { Content = list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }

        // ---------- outdated apps ----------
        Func<Task>? scanApps = null;
        if (StoreEdition.Allows(StoreFeature.AppUpdater))
        {
            var card = Card("Outdated apps");
            var body = new StackPanel { Spacing = 10 }; card.Children.Add(body);
            card.Children.Add(Open("Choose and update apps", AppUpdates_Click));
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
                        Rows(body, scan.Rows.Select(r => (r.Name, $"{r.Version}  →  {r.Available}")));
                    }
                    else body.Children.Add(Text(scan.Reading == ScanReading.NoUpdates ? "No app updates found." : "The update list could not be read."));
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { body.Children.Clear(); body.Children.Add(Text("Apps could not be checked: " + Plain.Why(ex))); }
            };
        }

        // ---------- driver updates ----------
        Func<Task>? scanDrivers = null;
        if (StoreEdition.Allows(StoreFeature.DriverScan))
        {
            var card = Card("Driver updates");
            var body = new StackPanel { Spacing = 10 }; card.Children.Add(body);
            card.Children.Add(Open("Review drivers", DriverUpdates_Click));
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
                        Rows(body, scan.Offered.Select(d => (d.Title, $"{d.Maker}  {d.Date}".Trim())));
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { body.Children.Clear(); body.Children.Add(Text("Drivers could not be checked: " + Plain.Why(ex))); }
            };
        }

        // ---------- automatic updates ----------
        if (StoreEdition.Allows(StoreFeature.AutoUpdates))
        {
            var card = Card("Automatic updates");
            void Switch(string header, string on, bool value, Action<bool> set)
            {
                var t = new ToggleSwitch { Header = header, OnContent = on, OffContent = "Off", IsOn = value };
                bool reverting = false;
                t.Toggled += async (_, _) =>
                {
                    if (reverting) return;
                    if (t.IsOn && !await AdminReady(StoreFeature.AutoUpdates)) { reverting = true; t.IsOn = false; reverting = false; return; }
                    set(t.IsOn); SaveSettings(); RefreshAutoSummary();
                };
                card.Children.Add(t);
            }
            Switch("Update my apps", "On: updated by themselves (winget). This accepts each publisher's package terms", cfg.AutoAppsOn, v => cfg.AutoAppsOn = v);
            Switch("Ask me before updating apps", "On: a notification asks first", cfg.AskUpdatesOn, v => cfg.AskUpdatesOn = v);
            Switch("Update my drivers", "On: drivers are looked for by themselves", cfg.AutoDriversOn, v => cfg.AutoDriversOn = v);
            card.Children.Add(Open("Schedule and more", AutoUpdates_Click));
        }

        await ShowToolPage("Apps & Updates", page, () => { _ = scanApps?.Invoke(); _ = scanDrivers?.Invoke(); }, () => cts.Cancel());
    }
}
