using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;

namespace MoveIt;

// New laptop: offers to apply the "Desktop shortcuts and wallpaper" package that arrived with a migration (see DesktopLook.cs).
// Shown after a receive that contains the package, and any time from Utilities > "Apply desktop look". Written, NOT compiled, NOT tested.
public sealed partial class MainWindow
{
    async void DesktopLookApply_Click(object s, RoutedEventArgs e)
    {
        try
        {
            var folder = dest;
            if (DesktopLook.FindManifest(folder) == null)
            {
                var picker = Init(new FolderPicker()); picker.FileTypeFilter.Add("*");
                var f = await picker.PickSingleFolderAsync();
                if (f == null) return;
                folder = f.Path;
            }
            if (DesktopLook.FindManifest(folder) == null) { await Msg("No desktop package here", "This folder has no DesktopLook folder. Send \"Desktop shortcuts and wallpaper\" from the old laptop first, then choose the folder where Move It saved the files."); return; }
            await OfferApplyDesktopLook(folder, false);
        }
        catch (Exception ex) { await Msg("Desktop look", "Something went wrong: " + ex.Message); }
    }

    async void DesktopLookUndo_Click(object s, RoutedEventArgs e)
    {
        try
        {
            if (!DesktopLook.CanUndo()) { await Msg("Undo desktop look", "Move It has nothing to undo: it did not add any desktop shortcuts or change the wallpaper on this laptop."); return; }
            if (!await Confirm("Undo desktop look?", "The shortcuts, links and Desktop files that Move It added go to the Recycle Bin, and your earlier wallpaper comes back. Icon positions are not changed back.", "Undo", "Cancel")) return;
            var (removed, back) = await Task.Run(() => DesktopLook.Undo());
            await Msg("Undo desktop look", $"{removed} item(s) moved to the Recycle Bin." + (back ? "\nEarlier wallpaper restored." : ""));
        }
        catch (Exception ex) { await Msg("Undo desktop look", "Something went wrong: " + ex.Message); }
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
            if (plan.Create.Count == 0 && plan.Urls == 0 && !plan.Wallpaper && !items && plan.MissingTarget.Count == 0)
            { if (!fromReceive) await Msg("Desktop look", "Nothing new to apply: the shortcuts are already on this Desktop."); return; }

            var t = $"Move It received the desktop of {(string.IsNullOrEmpty(m.FromDevice) ? "the old laptop" : m.FromDevice)}.\n\n" +
                    $"• {plan.Create.Count} shortcut(s) will be added to your Desktop" + (plan.Urls > 0 ? $" (+ {plan.Urls} Internet shortcut(s))" : "") + "\n" +
                    (plan.Exists.Count > 0 ? $"• {plan.Exists.Count} already on your Desktop: kept as they are\n" : "") +
                    (plan.MissingTarget.Count > 0 ? $"• {plan.MissingTarget.Count} skipped because the app or file is not on this laptop yet (install it, then run this again)\n" : "") +
                    (plan.Blocked.Count > 0 ? $"• {plan.Blocked.Count} skipped for safety (they start a script or command)\n" : "") +
                    (plan.Wallpaper ? "• Your wallpaper (one picture per screen) will be changed to the old laptop's picture\n" : "") +
                    (plan.Icons > 0 ? "• Desktop icons are placed where they were on the old laptop (not when \"Auto arrange icons\" is on)\n" : "") +
                    (items ? "• You will be asked about the other files and folders of the old Desktop next\n" : "") +
                    "\nNothing is replaced. You can undo this later from Utilities > Undo desktop look.";
            if (!await Confirm("Apply the old desktop here?", t, "Apply", "Not now")) return;

            var res = await Task.Run(() => DesktopLook.Apply(m, pkg, plan.Wallpaper));
            int copied = 0, skipped = 0;
            if (items && await Confirm("Copy the other Desktop files?", "Copy the files and folders of the old Desktop to your Desktop too?\nExisting names are kept, nothing is replaced, and the received copy stays in " + saveFolder + ".", "Copy", "No"))
                (copied, skipped) = await Task.Run(() => DesktopLook.CopyDesktopItems(saveFolder));

            await Msg("Desktop look applied",
                $"{res.Created} shortcut(s) added" + (res.Urls > 0 ? $", {res.Urls} Internet shortcut(s)" : "") + ".\n" +
                (res.IconsMoved > 0 ? $"{res.IconsMoved} icon(s) placed.\n" : "") +
                (plan.Wallpaper ? (res.WallpaperSet ? "Wallpaper changed.\n" : (res.WallpaperNote.Length > 0 ? res.WallpaperNote + "\n" : "")) : "") +
                (copied + skipped > 0 ? $"{copied} Desktop item(s) copied, {skipped} kept/skipped.\n" : "") +
                (res.Failed.Count > 0 ? $"Could not create: {string.Join(", ", res.Failed.Take(6))}\n" : ""));
        }
        catch (Exception ex) { if (!fromReceive) await Msg("Desktop look", "Something went wrong: " + ex.Message); }
    }
}
