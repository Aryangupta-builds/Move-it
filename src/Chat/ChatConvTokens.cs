using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MoveIt;

// Phase 1.1 token pass helpers: bubble runs (tight spacing for one sender, wider between senders), the 65 % bubble width,
// the floating "scroll to newest" button with the number of new messages, and the narrow-window conversation size.
public sealed partial class MainWindow
{
    FrameworkElement? chatNarrowConv;                              // the open conversation when the window is narrow (it replaces the page)
    readonly Dictionary<string, string?> chatAwayMark = new();     // per conversation: the newest message when the person scrolled up to read

    /// adds one bubble: 3 px under a bubble of the same sender, 10 px under another sender (a day chip brings its own space)
    static void ChatAddRun(StackPanel list, Border bubble, string runKey)
    {
        double top = 0;
        if (list.Children.Count > 0 && list.Children[list.Children.Count - 1] is Border prev && prev.Tag is string pk) top = pk == runKey ? 3 : 10;
        bubble.Margin = new Thickness(0, top, 0, 0);
        bubble.Tag = runKey;
        list.Children.Add(bubble);
    }

    /// bubbles are at most 65 % of the pane (and 540 px)
    static void ChatApplyBubbleMax(UIElement e, double max)
    {
        if (e is Border b)
        {
            if (b.Tag is string && b.Child is StackPanel) { b.MaxWidth = max; return; }
            if (b.Child != null) ChatApplyBubbleMax(b.Child, max);
        }
        else if (e is Panel p) { foreach (var c in p.Children) ChatApplyBubbleMax(c, max); }
        else if (e is ScrollViewer sv && sv.Content is UIElement c2) ChatApplyBubbleMax(c2, max);
    }

    string? ChatNewestId(string key)
    {
        try
        {
            if (key.StartsWith("g:")) { var gh = ChatGroupStore.History(key[2..]); return gh.Count > 0 ? gh[gh.Count - 1].Id : null; }
            var dh = ChatStore.History(key); return dh.Count > 0 ? dh[dh.Count - 1].Id : null;
        }
        catch { return null; }
    }

    /// incoming messages that arrived after the one that was newest when the person scrolled up
    int ChatUnreadBelow(string key)
    {
        try
        {
            if (!chatAwayMark.TryGetValue(key, out var mark)) return 0;
            if (key.StartsWith("g:"))
            {
                var h = ChatGroupStore.History(key[2..]);
                int i = mark == null ? -1 : h.FindIndex(x => x.Id == mark);
                if (mark != null && i < 0) return 0;
                return h.Skip(i + 1).Count(x => !x.Mine);
            }
            var d = ChatStore.History(key);
            int j = mark == null ? -1 : d.FindIndex(x => x.Id == mark);
            if (mark != null && j < 0) return 0;
            return d.Skip(j + 1).Count(x => !x.Mine);
        }
        catch { return 0; }
    }

    /// the round "scroll to newest" button (bottom right of the messages) with a count badge; Update() shows or hides it
    (FrameworkElement Host, Action Update) ChatJumpButton(string key, ScrollViewer scroll)
    {
        var btn = new Button
        {
            Content = new FontIcon { Glyph = "\uE70D", FontSize = 16 }, Width = 42, Height = 42, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(21),
            Background = ChatPBar, BorderBrush = ChatPLine, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 10, 0, 0)
        };
        ToolTipService.SetToolTip(btn, "Scroll to the newest message");
        AutomationProperties.SetName(btn, "Scroll to the newest message");
        var badgeText = new TextBlock { FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = chatDarkFlag ? ChatRgb("#0B0C0C") : ChatPWhite, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var badge = new Border { CornerRadius = new CornerRadius(10), MinWidth = 20, Height = 20, Padding = new Thickness(6, 0, 6, 0), Background = ChatPAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Child = badgeText, IsHitTestVisible = false };
        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 16, 14), Visibility = Visibility.Collapsed };
        host.Children.Add(btn); host.Children.Add(badge);
        Canvas.SetZIndex(badge, 1);

        void Update()
        {
            var away = scroll.ScrollableHeight - scroll.VerticalOffset;
            if (away > 160)
            {
                if (!chatAwayMark.ContainsKey(key)) chatAwayMark[key] = ChatNewestId(key);
                var n = ChatUnreadBelow(key);
                badgeText.Text = n > 99 ? "99+" : n.ToString(); badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetName(btn, n > 0 ? "Scroll to the newest message, " + n + " new" : "Scroll to the newest message");
                host.Visibility = Visibility.Visible;
            }
            else { chatAwayMark.Remove(key); badge.Visibility = Visibility.Collapsed; host.Visibility = Visibility.Collapsed; }
        }
        btn.Click += (_, _) =>
        {
            chatFromBottom[key] = 0; chatAwayMark.Remove(key);
            scroll.ChangeView(null, scroll.ScrollableHeight, null, false);
            badge.Visibility = Visibility.Collapsed; host.Visibility = Visibility.Collapsed;
        };
        return (host, Update);
    }

    /// narrow window: the open conversation fills the page (Back arrow in its header); it gets a fixed size so its header and composer stay in place
    void ChatFitNarrow(double windowW, double windowH)
    {
        if (chatNarrowConv == null) return;
        chatNarrowConv.Width = Math.Clamp(windowW - 80, 300, 860);
        chatNarrowConv.Height = Math.Max(420, ToolScroll.ActualHeight > 200 ? ToolScroll.ActualHeight - 70 : windowH - 150);   // under the slim top bar
    }
}
