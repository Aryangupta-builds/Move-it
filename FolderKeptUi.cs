using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Card "Folders MOVE IT keeps organized": every folder with background sorting turned on, with its mode, how many files were moved,
// when it was sorted last, and the buttons Sort now / Turn off / Undo sorting. Shown on the Organize page and on the Folder Sync dashboard.
public sealed partial class MainWindow
{
    // Tool pages (Auto updater, Organize a folder...) keep dialogOpen = true while they are on screen, so Confirm() would silently answer "no" there.
    // This question box has its own guard, so it works on top of a tool page, and it never shows two boxes at once.
    bool toolAsk;
    async Task<bool> AskOnToolPage(string title, string text, string yes, string no)
    {
        if (toolAsk) return false;
        toolAsk = true;
        try
        {
            var r = await new ContentDialog
            {
                Title = title, Content = new ScrollViewer { MaxHeight = 420, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } },
                PrimaryButtonText = yes, CloseButtonText = no, DefaultButton = ContentDialogButton.Close,
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
            return r == ContentDialogResult.Primary;
        }
        finally { toolAsk = false; }
    }

    static string ModeName(string m) => m switch { "size" => "by size", "date" => "by date", "custom" => "own rules", _ => "by type" };

    StackPanel BuildKeptFoldersCard(Action? onChanged)
    {
        var host = new StackPanel { Spacing = 10, Margin = new Thickness(0, 16, 0, 0) };
        void Draw()
        {
            host.Children.Clear();
            host.Children.Add(ToolHead("Folders MOVE IT keeps organized"));
            var list = FolderAuto.All();
            if (list.Count == 0)
            {
                host.Children.Add(new TextBlock { Text = "No folder is sorted in the background yet. Turn on \"Keep this folder sorted in the background\" above.", TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MiCaption"] });
                return;
            }
            host.Children.Add(new TextBlock { Text = "Sorting runs while MOVE IT is open (also hidden in the tray). If you close MOVE IT completely, sorting pauses and runs once when it starts again.", TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["MiCaption"] });
            foreach (var c in list)
            {
                var f = c; var (total, last, undoable) = FolderOrganizer.Stats(f.Folder);
                var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
                var title = new TextBlock { Text = f.Folder, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                var info = new TextBlock
                {
                    Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap,
                    Text = $"Sorted {ModeName(f.Mode)}" + (f.IncludeSub ? " (including sub-folders)" : "") + $"  •  {total} file(s) moved so far  •  last sorted: {(last?.ToString("g") ?? "not yet")}" + (Directory.Exists(f.Folder) ? "" : "  •  folder not found")
                };
                var sortNow = new Button { Content = "Sort now" }; ToolStyle(sortNow, true);
                var off = new Button { Content = "Turn off" }; ToolStyle(off);
                var undo = new Button { Content = "Undo sorting", IsEnabled = undoable > 0 || FolderOrganizer.LoadJournal(f.Folder).Created.Count > 0 }; ToolStyle(undo);
                sortNow.Click += async (_, _) =>
                {
                    sortNow.IsEnabled = false; status.Text = "Sorting…";
                    try { int n = await Task.Run(() => FolderAuto.SortNow(f)); if (n > 0) Toasts.Notify("Folder sorted", $"Moved {n} file(s) in {Path.GetFileName(f.Folder.TrimEnd((char)92))}."); status.Text = n == 0 ? "Nothing to sort right now." : $"Moved {n} file(s)."; }
                    catch (Exception ex) { status.Text = ex.Message; }
                    onChanged?.Invoke(); Draw();
                };
                off.Click += (_, _) => { FolderAuto.TurnOff(f.Folder); onChanged?.Invoke(); Draw(); };
                undo.Click += async (_, _) =>
                {
                    if (!await AskOnToolPage("Undo sorting?", "Every file that MOVE IT sorted in this folder goes back to where it was. Background sorting for this folder is turned off first, so it does not sort again at once.", "Undo sorting", "Cancel")) return;
                    FolderAuto.TurnOff(f.Folder);
                    var (back, errs) = FolderOrganizer.Undo(f.Folder);
                    status.Text = $"Put {back} file(s) back. Background sorting is off." + (errs.Count > 0 ? " " + string.Join("; ", errs.Take(3)) : "");
                    onChanged?.Invoke(); Draw();
                    host.Children.Add(new TextBlock { Text = status.Text, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
                };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                buttons.Children.Add(sortNow); buttons.Children.Add(off); buttons.Children.Add(undo);
                host.Children.Add(new StackPanel { Spacing = 6, Padding = new Thickness(0, 6, 0, 6), Children = { title, info, buttons, status } });
            }
        }
        Draw();
        return host;
    }
}
