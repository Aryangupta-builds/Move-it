using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Local Chat dialogs look like the rest of the app: short sections, a round icon each, plain words, one themed primary button.
public sealed partial class MainWindow
{
    /// one section of an information dialog: Segoe icon glyph, short heading, plain text (lines separated by \n)
    sealed record ChatInfoSection(string Glyph, string Head, string Text);

    /// the chat's information dialog: sections with icons and one themed button ("Got it")
    async Task ChatInfoDialog(string title, IReadOnlyList<ChatInfoSection> sections, string button = "Got it")
    {
        if (dialogOpen) return;
        dialogOpen = true;
        try
        {
            UpdateChatTheme();
            var list = new StackPanel { Spacing = 16, MinWidth = 340, MaxWidth = 460 };
            foreach (var s in sections)
            {
                var row = new Grid { ColumnSpacing = 14 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var icon = new Border
                {
                    Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Background = ChatPChip, VerticalAlignment = VerticalAlignment.Top,
                    Child = new FontIcon { Glyph = s.Glyph, FontSize = 17, Foreground = ChatPAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };
                var tx = new StackPanel { Spacing = 3 };
                var head = new TextBlock { Text = s.Head, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
                AutomationProperties.SetHeadingLevel(head, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
                tx.Children.Add(head);
                foreach (var line in s.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    tx.Children.Add(new TextBlock { Text = line, FontSize = 13, Foreground = ChatPSub, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                Grid.SetColumn(icon, 0); Grid.SetColumn(tx, 1);
                row.Children.Add(icon); row.Children.Add(tx);
                list.Children.Add(row);
            }
            var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = Math.Max(260, RootGrid.ActualHeight - 240), Padding = new Thickness(0, 0, 12, 0) };
            await new ContentDialog
            {
                Title = title, Content = scroll, PrimaryButtonText = button, DefaultButton = ContentDialogButton.Primary,
                PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
        }
        finally { dialogOpen = false; }
    }
}
