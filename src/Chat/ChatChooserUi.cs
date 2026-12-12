using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Chat: the same three choices as the Android app
public sealed partial class MainWindow
{
    FrameworkElement BuildChatChooser()
    {
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var menu = new StackPanel { Spacing = 12, MaxWidth = 640, Margin = new Thickness(24) };
        void Card(string title, string about, Action open)
        {
            var t = new StackPanel { Spacing = 4 };
            t.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            t.Children.Add(new TextBlock { Text = about, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
            var b = new Button { Content = t, Padding = new Thickness(20), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => { ToolTitle.Text = title; open(); };
            menu.Children.Add(b);
        }
        Card("Local Chat", "Devices on the same Wi-Fi or network. Nothing goes to the internet.", () => host.Content = BuildChatDevicesPanel());
        Card("Global Chat", "Paired devices over the internet, only while you allow it.", () =>
        {
            var list = new StackPanel { Spacing = 8, MaxWidth = 640, Margin = new Thickness(24) };
            var paired = ChatDevices.All().Where(d => d.Approved).ToList();
            if (paired.Count == 0) list.Children.Add(new TextBlock { Text = "No paired devices yet. Pair one in Local Chat first.", TextWrapping = TextWrapping.Wrap });
            foreach (var d in paired)
            {
                var b = new Button { Content = ChatProfiles.NameOf(d) + ": remote access", HorizontalAlignment = HorizontalAlignment.Stretch };
                b.Click += async (_, _) => await ChatRemoteDialog(d);
                list.Children.Add(b);
            }
            host.Content = new ScrollViewer { Content = list };
        });
        Card("Web Chat", "A browser on the same Wi-Fi. Messages disappear after 5 minutes and nothing is saved. Not encrypted.", () =>
        {
            var p = new StackPanel { Spacing = 12, MaxWidth = 640, Margin = new Thickness(24) };
            var link = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap };
            var go = new Button { Content = "Start Web Chat" };
            go.Click += (_, _) =>
            {
                if (WebChat.Running) { WebChat.Stop(); link.Text = ""; go.Content = "Start Web Chat"; return; }
                try { link.Text = WebChat.Start(); go.Content = "Stop Web Chat"; }
                catch (Exception ex) { link.Text = "Could not start: " + ex.Message; }
            };
            p.Children.Add(new TextBlock { Text = "Start, then open this link in a browser on each device, this laptop included.", TextWrapping = TextWrapping.Wrap });
            p.Children.Add(go); p.Children.Add(link);
            p.Unloaded += (_, _) => WebChat.Stop();
            host.Content = p;
        });
        host.Content = menu;
        return host;
    }
}
