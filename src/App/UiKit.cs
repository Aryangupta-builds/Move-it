using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Shared small builders so screens look and behave the same. No colours are defined here:
// everything uses the existing App.xaml styles (MiCaption etc.), so the frozen theme is untouched.
static class UiKit
{
    // Fills a Grid with value + caption tiles (completion summaries). Rows are created as needed.
    public static void StatGrid(Grid g, IReadOnlyList<(string label, string value)> tiles, int cols = 3)
    {
        g.Children.Clear(); g.ColumnDefinitions.Clear(); g.RowDefinitions.Clear();
        for (int i = 0; i < cols; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < (tiles.Count + cols - 1) / cols; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < tiles.Count; i++)
        {
            var sp = new StackPanel { Spacing = 2, Margin = new Thickness(0, 4, 0, 4) };
            sp.Children.Add(new TextBlock { Text = tiles[i].value, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = tiles[i].label, Style = (Style)Application.Current.Resources["MiCaption"], TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(sp, i % cols); Grid.SetRow(sp, i / cols); g.Children.Add(sp);
        }
    }

    // "2 min 5 s" style duration, used by every completion screen.
    public static string Duration(double secs)
        => secs < 60 ? $"{Math.Max(1, (int)Math.Round(secs))} s" : secs < 3600 ? $"{(int)secs / 60} min {(int)secs % 60} s" : $"{(int)secs / 3600} h {((int)secs % 3600) / 60} min";
}

// One settings-style row: icon, bold title, small caption. Replaces the same 8 lines of XAML that were repeated for every row.
// It is a normal Button, so Click, Style, IsEnabled and keyboard focus work as before.
public sealed class ActionRow : Button
{
    string glyph = "", title = "", caption = "";
    public string Glyph { get => glyph; set { glyph = value; Build(); } }
    public string Title { get => title; set { title = value; Build(); } }
    public string Caption { get => caption; set { caption = value; Build(); } }

    public ActionRow()
    {
        Style = (Style)Application.Current.Resources["SettingRowButton"];
        HorizontalAlignment = HorizontalAlignment.Stretch; HorizontalContentAlignment = HorizontalAlignment.Left;
    }

    void Build()
    {
        var g = new Grid { ColumnSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
        var sp = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (caption.Length > 0) sp.Children.Add(new TextBlock { Text = caption, Style = (Style)Application.Current.Resources["MiCaption"], TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(sp, 1); g.Children.Add(sp);
        var chev = new FontIcon { Glyph = "\uE76C", FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(chev, 2); g.Children.Add(chev);
        Content = g;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, title);
    }
}
