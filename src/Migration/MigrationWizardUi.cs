using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Step 1 of the 3-step flow ("Select what to transfer"): Auto or Manual, a preset, and a Pre-Flight card. It only sets the Complete PC checkboxes
// (MigrationSession -> CbXxx) and switches to the Complete PC mode; connecting and sending stay in the existing, proven Send flow.
// Written, NOT compiled, NOT tested.
public sealed partial class MainWindow
{
    async void Wizard_Click(object s, RoutedEventArgs e)
    {
        try
        {
            if (dialogOpen) return;
            RefreshCategorySizes();   // sizes feed the card; they fill in while the dialog is open at the latest on the next open
            var session = new MigrationSession();
            long freeThere = -1; PeerInfo? peerInfo = null;   // free space on the other laptop, only when one is already selected
            if (!string.IsNullOrEmpty(targetIp))
            {
                try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6)); var pi = await Sender.Probe(targetIp, targetCode, cts.Token); peerInfo = pi; freeThere = pi.Placement && pi.FreeAll >= 0 ? pi.FreeAll : pi.FreeBytes; }
                catch { freeThere = -1; }   // not reachable now: the check is done when you press Send
            }
            // MoveItBrain hardware gate: a laptop without a Bluetooth adapter never sees the Bluetooth step (the other laptop is checked again when connected)
            bool hasBt = true; DeviceCapabilities? here = null, there = null;
            try { here = await DeviceCapabilities.CachedAsync(); hasBt = here.Bluetooth != BluetoothState.NoAdapter; } catch { hasBt = true; }
            if (here != null && peerInfo != null) { there = DeviceCapabilities.FromPeer(peerInfo, here); if (there.Bluetooth == BluetoothState.NoAdapter) hasBt = false; }   // no adapter on EITHER laptop: no Bluetooth step
            var modeRadio = new RadioButtons { Header = "How should Move It decide?" };
            modeRadio.Items.Add("Auto: Move It picks everything sensible and applies it for you");
            modeRadio.Items.Add("Manual: I choose, and I confirm before anything is applied");
            modeRadio.SelectedIndex = 0;
            var presetRadio = new RadioButtons { Header = "Start from", Visibility = Visibility.Collapsed };
            foreach (var t in new[] { "Complete PC", "Files and apps", "Files only", "Custom" }) presetRadio.Items.Add(t);
            presetRadio.SelectedIndex = 0;
            var conflictRadio = new RadioButtons { Header = "If a file already exists on the new laptop", Visibility = Visibility.Collapsed };
            foreach (var t in new[] { "Skip identical files (keep both if they differ)", "Keep both", "Replace (a verified backup is made first)", "Ask me" }) conflictRadio.Items.Add(t);
            conflictRadio.SelectedIndex = (int)MigrationPrefs.Conflicts;   // same order as ConflictPolicy
            AutomationProperties.SetName(conflictRadio, "What to do with files that already exist");

            var boxes = new (string label, Func<MigrationChoices, bool> get, Action<MigrationChoices, bool> set)[]
            {
                ("Desktop", c => c.Desktop, (c, v) => c.Desktop = v), ("Documents", c => c.Documents, (c, v) => c.Documents = v),
                ("Downloads", c => c.Downloads, (c, v) => c.Downloads = v), ("Pictures", c => c.Pictures, (c, v) => c.Pictures = v),
                ("Videos", c => c.Videos, (c, v) => c.Videos = v), ("Music", c => c.Music, (c, v) => c.Music = v),
                ("Browser bookmarks", c => c.Browser, (c, v) => c.Browser = v), ("Game saves", c => c.Games, (c, v) => c.Games = v),
                ("Editor settings", c => c.Dev, (c, v) => c.Dev = v), ("App list (reinstall with winget / Store)", c => c.Apps, (c, v) => c.Apps = v),
                ("Desktop look and Windows personalization", c => c.DesktopLook, (c, v) => c.DesktopLook = v), ("Bluetooth device list", c => c.Bluetooth, (c, v) => c.Bluetooth = v),
            };
            var list = new StackPanel { Spacing = 2, Visibility = Visibility.Collapsed };
            var card = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
            var cbs = new List<CheckBox>(); bool syncing = false;

            void Refresh()
            {
                syncing = true;
                if (!hasBt) session.Choices.Bluetooth = false;
                for (int i = 0; i < boxes.Length; i++) { cbs[i].Visibility = !hasBt && boxes[i].label.StartsWith("Bluetooth") ? Visibility.Collapsed : Visibility.Visible; cbs[i].IsChecked = boxes[i].get(session.Choices); cbs[i].IsEnabled = session.Mode == MigrationMode.Manual; }
                syncing = false;
                presetRadio.Visibility = list.Visibility = conflictRadio.Visibility = session.Mode == MigrationMode.Manual ? Visibility.Visible : Visibility.Collapsed;
                long bytes = 0;
                foreach (var (cb, c) in Map()) if (c(session.Choices)) bytes += catBytes.TryGetValue(cb, out var b) ? b : 0;
                string why = "";
                if (here != null)
                {
                    var plan = MoveItBrain.Plan(new BrainInput(session.Mode, session.Choices, here, there ?? here, SourceDrives(session.Mode), bytes, 0, 0, Environment.UserName, 0));
                    why = "\n\nWhy (MoveItBrain)\n• " + string.Join("\n• ", plan.Decisions.Take(8).Select(x => x.Topic + ": " + x.Reason)) +
                          (there == null ? "\n• The other laptop is checked when you connect." : "");
                }
                var d = session.Card(bytes, 0, freeThere >= 0 ? freeThere : long.MaxValue / 4, 0, 0, 0, 0, 0);
                card.Text = "What Move It will do\n• " + (d.Included.Count == 0 ? "Nothing selected yet" : string.Join("\n• ", d.Included)) +
                            $"\n\nAbout {AppInfo.Fmt(bytes)} of files. " + (freeThere >= 0 ? $"The other laptop has {AppInfo.Fmt(freeThere)} free; about {AppInfo.Fmt(Math.Max(0, d.FreeAfterBytes))} would be left." + (d.Fits ? "" : " " + d.Warnings.FirstOrDefault()) : "Free space on the other laptop is checked when you connect.") + " Junk and rebuildable folders are left out. " +
                            (hasBt ? "" : " Bluetooth skipped: no adapter on this PC.") +
                            (session.Mode == MigrationMode.Auto ? "Everything is applied on the new laptop after it is verified; you can undo the desktop look in one click." : "You confirm before anything is applied.") + why;
            }
            IEnumerable<(CheckBox, Func<MigrationChoices, bool>)> Map() => new (CheckBox, Func<MigrationChoices, bool>)[]
            {
                (CbDesktop, c => c.Desktop), (CbDocuments, c => c.Documents), (CbDownloads, c => c.Downloads), (CbPictures, c => c.Pictures), (CbVideos, c => c.Videos),
                (CbMusic, c => c.Music), (CbBrowser, c => c.Browser), (CbGames, c => c.Games), (CbDev, c => c.Dev), (CbApps, c => c.Apps), (CbDesktopLook, c => c.DesktopLook), (CbBluetooth, c => c.Bluetooth),
            };

            for (int i = 0; i < boxes.Length; i++)
            {
                int k = i; var cb = new CheckBox { Content = boxes[i].label };
                AutomationProperties.SetName(cb, boxes[i].label);
                cb.Click += (_, _) => { if (syncing) return; session.Edit(c => boxes[k].set(c, cb.IsChecked == true)); presetRadio.SelectedIndex = 3; Refresh(); };
                cbs.Add(cb); list.Children.Add(cb);
            }
            modeRadio.SelectionChanged += (_, _) => { session.ChooseMode(modeRadio.SelectedIndex == 0 ? MigrationMode.Auto : MigrationMode.Manual); Refresh(); };
            presetRadio.SelectionChanged += (_, _) => { if (presetRadio.SelectedIndex is >= 0 and <= 3) { session.UsePreset((MigrationPreset)presetRadio.SelectedIndex); Refresh(); } };

            var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
            panel.Children.Add(modeRadio); panel.Children.Add(presetRadio);
            panel.Children.Add(new ScrollViewer { MaxHeight = 260, Content = list }); panel.Children.Add(conflictRadio); panel.Children.Add(card);
            Refresh();

            dialogOpen = true; ContentDialogResult r;
            try
            {
                r = await new MiDialog
                {
                    Title = "Step 1 of 3: what to transfer", Content = new ScrollViewer { Content = panel }, PrimaryButtonText = "Use this", CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
                }.ShowAsync();
            }
            finally { dialogOpen = false; }
            if (r != ContentDialogResult.Primary || !session.CanContinue) return;

            MigrationPrefs.Conflicts = session.Mode == MigrationMode.Manual && conflictRadio.SelectedIndex is >= 0 and <= 3 ? (ConflictPolicy)conflictRadio.SelectedIndex : ConflictPolicy.SkipIdentical;
            MigrationPrefs.Mode = session.Mode;   // the receiving side asks before applying when Manual
            ModeRadio.SelectedIndex = 2;   // Complete PC
            foreach (var (cb, c) in Map()) cb.IsChecked = c(session.Choices);
            await Msg("Step 2 of 3: connect", "Your choices are set. Pick the other laptop above, then press Send. Move It uses the fastest link it finds, verifies every file and " +
                (session.Mode == MigrationMode.Auto ? "applies everything on the new laptop for you." : "asks before applying anything on the new laptop."));
        }
        catch (Exception ex) { await Msg("Migration wizard", "Something went wrong: " + Plain.Why(ex)); }
    }

    // used space of the other fixed drives of THIS laptop (Auto sends them too; Manual only when the person adds a drive in the file picker)
    static Dictionary<string, long> SourceDrives(MigrationMode mode)
    {
        var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (mode != MigrationMode.Auto) return d;
        try
        {
            string sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
            foreach (var v in DriveInfo.GetDrives())
                try { if (v.DriveType == DriveType.Fixed && v.IsReady && !string.Equals(v.Name, sys, StringComparison.OrdinalIgnoreCase)) d[v.Name.Substring(0, 1).ToUpperInvariant()] = v.TotalSize - v.AvailableFreeSpace; } catch { }
        }
        catch { }
        return d;
    }
}
