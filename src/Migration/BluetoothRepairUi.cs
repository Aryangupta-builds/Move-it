using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// New laptop: the "Bluetooth Re-Pair Assistant" (see BluetoothMigration.cs). Shows every device of the old laptop with its state
// (Ready to pair / Already paired / Skipped), a "Pair now" button that opens the Windows Bluetooth page, and ticks devices off live while
// the person pairs them. Nothing is paired silently. Written, NOT compiled, NOT tested.
public sealed partial class MainWindow
{
    // One place for everything that is offered after a receive, one dialog at a time (two ContentDialogs cannot be open together).
    async Task OfferAfterReceive(string saveFolder)
    {
        MigrationReport.Begin();
        if (DesktopLook.FindManifest(saveFolder) != null) await OfferApplyDesktopLook(saveFolder, true);   // the old laptop sent its desktop shortcuts and wallpaper
        if (BluetoothMigration.FindManifest(saveFolder) != null) await OfferBluetoothRepair(saveFolder, true);
        if (!MigrationReport.HasEntries) return;
        var path = MigrationReport.SaveReceiver();
        await Msg("Migration report", MigrationReport.Receiver() + (path != null ? "\nSaved: " + path : ""));
    }

    async Task OfferBluetoothRepair(string saveFolder, bool fromReceive)
    {
        try
        {
            var mf = BluetoothMigration.FindManifest(saveFolder); if (mf == null) return;
            var m = BluetoothMigration.Read(mf);
            if (m == null) { if (!fromReceive) await Msg("Bluetooth devices", "The Bluetooth list could not be read."); return; }
            if (m.Devices.Count == 0) { if (!fromReceive) await Msg("Bluetooth devices", "The list from the old laptop is empty."); return; }
            if (dialogOpen) return;

            var (rows, note) = await BluetoothMigration.CheckAsync(m, CancellationToken.None);
            var list = new StackPanel { Spacing = 8 };
            var head = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
            var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
            panel.Children.Add(head);
            panel.Children.Add(new ScrollViewer { MaxHeight = 360, Content = list });
            if (note.Length > 0) panel.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 12 });

            void Render(List<BluetoothMigration.Row> r)
            {
                list.Children.Clear();
                int todo = r.Count(x => x.State == BluetoothMigration.RePairState.ReadyToPair);
                head.Text = todo == 0 ? "All done. Every device on the list is paired here or skipped."
                    : $"{todo} device(s) from {(m.FromDevice.Length == 0 ? "the old laptop" : m.FromDevice)} still need pairing. Put the device in pairing mode, then press Pair now.";
                foreach (var row in r)
                {
                    var d = row.Device;
                    var g = new Grid { ColumnSpacing = 12 };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.Children.Add(new FontIcon { Glyph = BluetoothMigration.Glyph(d.Category), FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
                    var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    txt.Children.Add(new TextBlock { Text = d.Name.Length > 0 ? d.Name : "Unnamed device", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                    txt.Children.Add(new TextBlock
                    {
                        Style = (Style)Application.Current.Resources["MiCaption"],
                        Text = d.Category + (d.Vendor.Length > 0 ? " · " + d.Vendor : "") + "  ·  " + row.State switch
                        { BluetoothMigration.RePairState.AlreadyPaired => "Already paired ✓", BluetoothMigration.RePairState.Skipped => "Skipped", _ => "Ready to pair" }
                    });
                    Grid.SetColumn(txt, 1); g.Children.Add(txt);
                    if (row.State != BluetoothMigration.RePairState.AlreadyPaired)
                    {
                        var btn = new Button { Content = row.State == BluetoothMigration.RePairState.Skipped ? "Undo skip" : "Skip", VerticalAlignment = VerticalAlignment.Center };
                        AutomationProperties.SetName(btn, (row.State == BluetoothMigration.RePairState.Skipped ? "Undo skip for " : "Skip ") + d.Name);
                        btn.Click += async (_, _) => { BluetoothMigration.SetSkipped(d, row.State != BluetoothMigration.RePairState.Skipped); Render((await BluetoothMigration.CheckAsync(m, CancellationToken.None)).rows); };
                        Grid.SetColumn(btn, 2); g.Children.Add(btn);
                    }
                    list.Children.Add(g);
                }
            }
            Render(rows);

            using var watcher = BluetoothMigration.Watch(() => DispatcherQueue.TryEnqueue(async () =>
            {
                try { Render((await BluetoothMigration.CheckAsync(m, CancellationToken.None)).rows); } catch { }   // ticks devices off while the person pairs them
            }));

            dialogOpen = true;
            try
            {
                var dlg = new MiDialog
                {
                    Title = "Re-pair your Bluetooth devices", Content = panel,
                    PrimaryButtonText = "Pair now", CloseButtonText = "Close", DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
                };
                // keep the dialog open while Windows' Bluetooth page is used, so devices tick off live
                dlg.PrimaryButtonClick += async (s, a) =>
                {
                    a.Cancel = true;
                    if (!await BluetoothMigration.OpenSettingsAsync()) head.Text = "Windows could not open the Bluetooth page. Open Settings > Bluetooth & devices yourself.";
                };
                await dlg.ShowAsync();
            }
            finally { dialogOpen = false; }
            var (after, _) = await BluetoothMigration.CheckAsync(m, CancellationToken.None);
            int paired = after.Count(x => x.State == BluetoothMigration.RePairState.AlreadyPaired), todo = after.Where(x => x.State == BluetoothMigration.RePairState.ReadyToPair).Count();
            if (paired > 0) MigrationReport.Record(ReportGroup.AutoApplied, $"{paired} Bluetooth device(s) paired on this laptop");
            if (todo > 0) MigrationReport.Record(ReportGroup.NeedsManualStep, $"{todo} Bluetooth device(s) still to pair: " + string.Join(", ", after.Where(x => x.State == BluetoothMigration.RePairState.ReadyToPair).Take(6).Select(x => x.Device.Name)));
        }
        catch (Exception ex) { if (!fromReceive) await Msg("Bluetooth devices", "Something went wrong: " + Plain.Why(ex)); }
    }
}
