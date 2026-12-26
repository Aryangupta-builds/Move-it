using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;

namespace MoveIt;

// New laptop: offers to apply the "Desktop shortcuts and wallpaper" package that arrived with a migration (see DesktopLook.cs).
// Applied by itself after a receive that contains the package; Undo is in the popup and on the History page. Written, NOT compiled, NOT tested.
public sealed partial class MainWindow
{
    async void DesktopLookUndo_Click(object s, RoutedEventArgs e)
    {
        try
        {
            if (!DesktopLook.CanUndo()) { await Msg("Undo desktop look", "Move It has nothing to undo: it did not add any desktop shortcuts or change the wallpaper on this laptop."); return; }
            if (!await Confirm("Undo desktop look?", "The shortcuts, links and Desktop files that Move It added go to the Recycle Bin, and your earlier wallpaper and Windows look settings (theme, accent, taskbar, File Explorer, mouse) come back. Icon positions are not changed back.", "Undo", "Cancel")) return;
            var (removed, back) = await Task.Run(() => DesktopLook.Undo());
            await Msg("Undo desktop look", $"{removed} item(s) moved to the Recycle Bin." + (back ? "\nEarlier wallpaper restored." : ""));
        }
        catch (Exception ex) { await Msg("Undo desktop look", "Something went wrong: " + Plain.Why(ex)); }
    }

    // Manual mode: one checkbox per group of Windows look settings. Returns the ticked groups (empty = none; Cancel = none).
    async Task<List<string>> AskPersonalizationGroups(Dictionary<string, int> preview)
    {
        var panel = new Microsoft.UI.Xaml.Controls.StackPanel { Spacing = 6 };
        panel.Children.Add(new Microsoft.UI.Xaml.Controls.TextBlock { Text = "Which Windows look settings should be copied from the old laptop? You can undo them later from History.", TextWrapping = TextWrapping.Wrap });
        var boxes = new List<Microsoft.UI.Xaml.Controls.CheckBox>();
        foreach (var g in DesktopPersonalization.Groups.Where(preview.ContainsKey))
        { var cb = new Microsoft.UI.Xaml.Controls.CheckBox { Content = $"{g} ({preview[g]})", Tag = g, IsChecked = true }; boxes.Add(cb); panel.Children.Add(cb); }
        if (dialogOpen) return new List<string>();
        dialogOpen = true;
        try
        {
            var r = await new MiDialog { Title = "Windows look settings", Content = panel, PrimaryButtonText = "Apply selected", CloseButtonText = "Skip", DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Primary, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            return r == Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary ? boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList() : new List<string>();
        }
        finally { dialogOpen = false; }
    }

    // Manual mode, Windows 11: Taskbar left or centred (null = leave the taskbar as it is)
    async Task<bool?> AskTaskbarAlignment(bool oldLaptopHadIt)
    {
        if (dialogOpen) return null;
        var radio = new Microsoft.UI.Xaml.Controls.RadioButtons { Header = "Where should the taskbar icons be?" };
        radio.Items.Add("Leave my taskbar as it is"); radio.Items.Add("Left (like Windows 10)"); radio.Items.Add("Centred (Windows 11 default)");
        radio.SelectedIndex = 0;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(radio, "Taskbar position");
        var panel = new Microsoft.UI.Xaml.Controls.StackPanel { Spacing = 8 };
        panel.Children.Add(new Microsoft.UI.Xaml.Controls.TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Text = oldLaptopHadIt ? "The old laptop's choice is replaced by yours." : "Windows 10 has no centred taskbar, so Move It asks. You can undo this later from History." });
        panel.Children.Add(radio);
        dialogOpen = true;
        try
        {
            var r = await new MiDialog { Title = "Taskbar position", Content = panel, PrimaryButtonText = "OK", CloseButtonText = "Skip", DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Primary, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            if (r != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary || radio.SelectedIndex == 0) return null;
            return radio.SelectedIndex == 2;
        }
        finally { dialogOpen = false; }
    }

    async Task OfferApplyDesktopLook(string saveFolder, bool fromReceive)
    {
        try
        {
            var mf = DesktopLook.FindManifest(saveFolder); if (mf == null) return;
            var m = DesktopLook.Read(mf);
            if (m == null) { if (!fromReceive) await Msg("Desktop look", "The desktop package could not be read."); return; }
            var pkg = Path.GetDirectoryName(mf)!;
            var plan = await Task.Run(() => DesktopLook.Preview(m, pkg));
            bool items = DesktopLook.HasDesktopItems(saveFolder);
            var look = DesktopPersonalization.Read(pkg);                                   // theme, accent, taskbar, Explorer, mouse (allow-list only)
            var lookPreview = look == null ? new Dictionary<string, int>() : await Task.Run(() => DesktopPersonalization.Preview(look));
            if (plan.Create.Count == 0 && plan.Urls == 0 && !plan.Wallpaper && !items && plan.MissingTarget.Count == 0 && lookPreview.Count == 0)
            { if (!fromReceive) await Msg("Desktop look", "Nothing new to apply: the shortcuts are already on this Desktop."); return; }

            var t = $"Move It received the desktop of {(string.IsNullOrEmpty(m.FromDevice) ? "the old laptop" : m.FromDevice)}.\n\n" +
                    $"• {plan.Create.Count} shortcut(s) will be added to your Desktop" + (plan.Urls > 0 ? $" (+ {plan.Urls} Internet shortcut(s))" : "") + "\n" +
                    (plan.Exists.Count > 0 ? $"• {plan.Exists.Count} already on your Desktop: kept as they are\n" : "") +
                    (plan.MissingTarget.Count > 0 ? $"• {plan.MissingTarget.Count} skipped because the app or file is not on this laptop yet\n" : "") +
                    (plan.Blocked.Count > 0 ? $"• {plan.Blocked.Count} skipped for safety (they start a script or command)\n" : "") +
                    (plan.Wallpaper ? "• Your wallpaper (one picture per screen) will be changed to the old laptop's picture\n" : "") +
                    (plan.Icons > 0 ? "• Desktop icons are placed where they were on the old laptop (not when \"Auto arrange icons\" is on)\n" : "") +
                    (lookPreview.Count > 0 ? $"• Windows look will be set like the old laptop: {DesktopPersonalization.Describe(lookPreview)}\n" : "") +
                    (items ? "• You will be asked about the other files and folders of the old Desktop next\n" : "") +
                    "\nNothing is replaced. You can undo this later from History > Undo desktop look.";
            if (!fromReceive && !await Confirm("Apply the old desktop here?", t, "Apply", "Not now")) return;   // after a transfer it is applied by itself

            var res = await Task.Run(() => DesktopLook.Apply(m, pkg, plan.Wallpaper));
            List<string>? picked = null;   // null = every group (Auto)
            if (look != null && lookPreview.Count > 0 && MigrationPrefs.Mode == MigrationMode.Manual) picked = await AskPersonalizationGroups(lookPreview);
            if (MigrationPrefs.Mode == MigrationMode.Manual && DesktopPersonalization.OnWin11 && await AskTaskbarAlignment(look?.Items.Any(i => i.Name == "TaskbarAl") == true) is bool centred)
            {
                look ??= new DesktopPersonalization.Snapshot(); DesktopPersonalization.SetTaskbarAlignment(look, centred);
                lookPreview[DesktopPersonalization.GTaskbar] = 1;
                if (picked != null && !picked.Contains(DesktopPersonalization.GTaskbar)) picked.Add(DesktopPersonalization.GTaskbar);
            }
            var pres = look != null && lookPreview.Count > 0 && (picked == null || picked.Count > 0) ? await Task.Run(() => DesktopPersonalization.Apply(look, picked)) : null;
            if (res.Created > 0) MigrationReport.Record(ReportGroup.AutoApplied, $"{res.Created} desktop shortcut(s)" + (res.Urls > 0 ? $" and {res.Urls} Internet shortcut(s)" : ""));
            if (res.WallpaperSet) MigrationReport.Record(ReportGroup.AutoApplied, "Wallpaper");
            if (res.IconsMoved > 0) MigrationReport.Record(ReportGroup.AutoApplied, $"{res.IconsMoved} desktop icon position(s)");
            if (pres != null && pres.Changed > 0) MigrationReport.Record(ReportGroup.AutoApplied, $"{pres.Changed} Windows look setting(s): {string.Join(", ", pres.Groups).ToLowerInvariant()}");
            if (plan.MissingTarget.Count > 0) MigrationReport.Record(ReportGroup.NeedsManualStep, $"{plan.MissingTarget.Count} desktop shortcut(s) skipped because the app is not installed yet. Install the apps, then run Apply desktop look again.");
            if (res.Failed.Count > 0) MigrationReport.Record(ReportGroup.NeedsManualStep, $"{res.Failed.Count} shortcut(s) could not be created: {string.Join(", ", res.Failed.Take(4))}");
            if (pres != null && pres.NeedsSignOut) MigrationReport.Record(ReportGroup.NeedsManualStep, "Taskbar / File Explorer settings may need File Explorer to be reopened or a sign-out.");
            int copied = 0, skipped = 0;
            if (items && await Confirm("Copy the other Desktop files?", "Copy the files and folders of the old Desktop to your Desktop too?\nExisting names are kept, nothing is replaced, and the received copy stays in " + saveFolder + ".", "Copy", "No"))
                (copied, skipped) = await Task.Run(() => DesktopLook.CopyDesktopItems(saveFolder));

            var summary =
                $"{res.Created} shortcut(s) added" + (res.Urls > 0 ? $", {res.Urls} Internet shortcut(s)" : "") + ".\n" +
                (res.IconsMoved > 0 ? $"{res.IconsMoved} icon(s) placed.\n" : "") +
                (pres != null && pres.Changed > 0 ? $"{pres.Changed} Windows look setting(s) applied ({string.Join(", ", pres.Groups).ToLowerInvariant()})." + (pres.NeedsSignOut ? " Taskbar and File Explorer changes may need File Explorer to be reopened or a sign-out." : "") + "\n" : "") +
                (plan.Wallpaper ? (res.WallpaperSet ? "Wallpaper changed.\n" : (res.WallpaperNote.Length > 0 ? res.WallpaperNote + "\n" : "")) : "") +
                (copied + skipped > 0 ? $"{copied} Desktop item(s) copied, {skipped} kept/skipped.\n" : "") +
                (res.Failed.Count > 0 ? $"Could not create: {string.Join(", ", res.Failed.Take(6))}\n" : "");
            // Undo is the first button on purpose: closing the popup with Esc keeps the new look
            if (await Confirm("Desktop look applied", summary + "\nYou can also undo later from History.", "Undo desktop look", "Keep"))
            {
                var (removed, back) = await Task.Run(() => DesktopLook.Undo());
                await Msg("Desktop look removed", $"{removed} item(s) moved to the Recycle Bin." + (back ? "\nEarlier wallpaper restored." : ""));
            }
        }
        catch (Exception ex) { if (!fromReceive) await Msg("Desktop look", "Something went wrong: " + Plain.Why(ex)); }
    }
}
