using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Folder Sync starts on its own page inside the app (like the other tools): what it is, how it works, what it deletes and what it does not,
// then the two folders and the mode are chosen on the same page. No "Step 1 / Step 2" message boxes.
// The only Windows window left is the folder chooser itself (Windows has no other way to browse folders).
// Everything written here is true for the code in FolderSync.cs / SyncDash.cs / SyncNetUi.cs.
public sealed partial class MainWindow
{
    async void Sync_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        dialogOpen = true;
        string? a = null, b = null; bool two = false, go = false;
        try
        {
            var p = new StackPanel { Spacing = 14, Padding = new Thickness(0, 6, 8, 24) };      // left column: what it is and how it works
            var q = new StackPanel { Spacing = 14, Padding = new Thickness(0, 6, 8, 24) };      // right column: choose the folders, then what is available

            Border Card(string heading, params UIElement[] items)
            {
                var sp = new StackPanel { Spacing = 8 };
                sp.Children.Add(new TextBlock { Text = heading, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap });
                foreach (var i in items) sp.Children.Add(i);
                return new Border { Padding = new Thickness(16, 14, 16, 14), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 128, 128, 128)), Child = sp };
            }
            TextBlock Line(string t) => new() { Text = t, TextWrapping = TextWrapping.Wrap, FontSize = 13 };

            // top: what it is
            var head = new Grid { ColumnSpacing = 16, Padding = new Thickness(16), CornerRadius = new CornerRadius(16) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(34, StepAnim.Blue.R, StepAnim.Blue.G, StepAnim.Blue.B));
            var icon = StepAnim.Icon("\uE895", StepAnim.Blue, "bob");
            var tx = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            tx.Children.Add(new TextBlock { Text = "Keep two folders the same", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            tx.Children.Add(Caption("Folder Sync copies new and changed files between two folders. It runs only when you start it. It is not needed for a normal migration."));
            Grid.SetColumn(tx, 1); head.Children.Add(icon); head.Children.Add(tx); p.Children.Add(head);

            // how it works
            p.Children.Add(Card("How it works",
                Line("1.  Choose the source folder and the destination folder below."),
                Line("2.  Move It compares both folders. Nothing is copied yet."),
                Line("3.  You see a preview: what will be copied, what is the same, what clashes, what was deleted on one side."),
                Line("4.  You press Sync now. Only then files are copied.")));

            // what is deleted and what is not
            p.Children.Add(Card("What is deleted and what is not",
                Line("Nothing is deleted by itself. A file that was deleted on one side is only listed. It is removed from the other side only if you tick that file."),
                Line("A ticked file is moved into a folder named .moveit-sync-trash inside the folder. It is not erased."),
                Line("If a file changed on both sides, it is a conflict. Move It never overwrites it by itself. You choose which version to keep, or keep both."),
                Line("Before existing files are replaced, you are asked if you want a backup first."),
                Line("One-way: extra files in the destination are left alone. Two-way: new and changed files are copied both ways.")));

            // what is really built
            var availableCard = Card("What is available",
                Line("Folder Sync (this page): two folders this PC can open, for example a shared folder on the other laptop."),
                Line("Folder Sync dashboard: saved pairs. Run, pause or stop a pair and see its history."),
                Line("Folder Sync with the other laptop: over the Move It connection. The other laptop must be on its Receive screen and must have allowed it."),
                Line("Optional for a saved folder pair on this PC (not for a pair with the other laptop): a check every 15 minutes, or automatic copy of new and changed files. Both work only while Move It is open, they are off until you turn them on, and they never delete."),
                Line("Not available: real-time sync, cloud sync, and sync while Move It is closed."));

            // choose folders
            var aTxt = new TextBlock { Text = "Not chosen", TextWrapping = TextWrapping.Wrap, FontSize = 13 };
            var bTxt = new TextBlock { Text = "Not chosen", TextWrapping = TextWrapping.Wrap, FontSize = 13 };
            var warn = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 245, 158, 11)), Visibility = Visibility.Collapsed };
            var mode = new RadioButtons { Header = "Mode" };
            mode.Items.Add("One-way: copy changes from the source to the destination");
            mode.Items.Add("Two-way: also copy changes from the destination back");
            mode.SelectedIndex = 0;
            var start = new Button { Content = "Compare and preview", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false }; ToolStyle(start, true);

            void Refresh()
            {
                aTxt.Text = a ?? "Not chosen"; bTxt.Text = b ?? "Not chosen"; warn.Visibility = Visibility.Collapsed; start.IsEnabled = false;
                if (a == null || b == null) return;
                string na = Path.TrimEndingDirectorySeparator(a) + "\\", nb = Path.TrimEndingDirectorySeparator(b) + "\\";
                if (BadSyncFolder(a) || BadSyncFolder(b) || na.StartsWith(nb, StringComparison.OrdinalIgnoreCase) || nb.StartsWith(na, StringComparison.OrdinalIgnoreCase))
                { warn.Text = "This choice is not allowed. Do not choose a drive, your whole user folder, system or app folders, or one folder inside the other."; warn.Visibility = Visibility.Visible; return; }
                start.IsEnabled = true;
            }
            Button Choose(Action<string> set)
            {
                var c = new Button { Content = "Choose" }; ToolStyle(c);
                c.Click += async (_, _) => { string? d; try { d = await PickDir(); } catch { d = null; } if (d != null) { set(d); Refresh(); } };
                return c;
            }
            Grid FolderRow(string label, TextBlock path, Button choose)
            {
                var g = new Grid { ColumnSpacing = 10 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                t.Children.Add(new TextBlock { Text = label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }); t.Children.Add(path);
                Grid.SetColumn(choose, 1); g.Children.Add(t); g.Children.Add(choose);
                return g;
            }
            mode.SelectionChanged += (_, _) => two = mode.SelectedIndex == 1;
            start.Click += (_, _) => { go = true; two = mode.SelectedIndex == 1; CloseToolPage(); };
            q.Children.Add(Card("Choose the folders", FolderRow("Source folder", aTxt, Choose(d => a = d)), FolderRow("Destination folder", bTxt, Choose(d => b = d)), warn, mode, start));
            q.Children.Add(availableCard);

            ScrollViewer Col(StackPanel c) => new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, Content = c };
            // 16:9: the explanation on the left, the choice (folders, mode, button) and what is available on the right; each column scrolls by itself
            var page = TwoColPage(Col(p), Col(q), 1, 1, 96, 1400, 380);
            await ShowToolPage("Folder Sync", page, () => { ToolBody.MaxWidth = 1400; FitBody(ToolScroll, ToolBody); }, null);
        }
        finally { dialogOpen = false; }
        if (!go || a == null || b == null) return;
        bool ok = await RunSync(a, b, two);
        if (ok) await OfferSavePair(a, b, two);
    });
}
