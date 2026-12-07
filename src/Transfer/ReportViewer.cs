using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Shows transfer reports inside MoveIt (no Notepad / Explorer). Tapping a row in History opens the matching report.
public sealed partial class MainWindow
{
    void HistList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not HistoryRow row) return;
        _ = ShowReportViewer(row.Time);
    }

    static DateTime? ReportTime(string path)
    {
        var n = Path.GetFileNameWithoutExtension(path);   // report_yyyyMMdd_HHmmss
        if (n.Length < 15) return null;
        return DateTime.TryParseExact(n.Substring(n.Length - 15), "yyyyMMdd_HHmmss", null, System.Globalization.DateTimeStyles.None, out var t) ? t : null;
    }

    async Task ShowReportViewer(DateTime? near)
    {
        if (dialogOpen) return;
        Directory.CreateDirectory(ReportStore.Folder);
        var files = Directory.GetFiles(ReportStore.Folder, "report_*.txt").OrderByDescending(f => f).Take(60).ToList();
        if (files.Count == 0) { await Msg("No reports yet", "A report is saved after every transfer. Do a transfer first."); return; }

        int pick = 0;
        if (near is DateTime want)
        {
            // History is written right after the report, so choose the report closest in time (within 5 minutes)
            double best = double.MaxValue;
            for (int i = 0; i < files.Count; i++)
            {
                var t = ReportTime(files[i]); if (t == null) continue;
                var d = Math.Abs((t.Value - want).TotalSeconds);
                if (d < best) { best = d; pick = i; }
            }
            if (best > 300) { await Msg("No report", "There is no saved report for this transfer (it may be from an older version)."); return; }
        }

        var box = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 260, MaxHeight = 380, MinWidth = 420, FontFamily = new FontFamily("Consolas") };
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var f in files) combo.Items.Add(ReportTime(f)?.ToString("d MMM yyyy, h:mm:ss tt") ?? Path.GetFileName(f));
        void Load(int i) { try { box.Text = File.ReadAllText(files[i]); } catch (Exception ex) { box.Text = "Cannot read this report: " + ex.Message; } }
        combo.SelectionChanged += (s, a) => { if (combo.SelectedIndex >= 0) Load(combo.SelectedIndex); };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(combo); panel.Children.Add(box);
        combo.SelectedIndex = pick;

        dialogOpen = true;
        try
        {
            var r = await new ContentDialog { Title = "Transfer report", Content = panel, CloseButtonText = "Close", SecondaryButtonText = "Open folder", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            if (r == ContentDialogResult.Secondary)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ReportStore.Folder) { UseShellExecute = true });
        }
        finally { dialogOpen = false; }
    }
}
