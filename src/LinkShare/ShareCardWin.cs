using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MoveIt;

// The MOVE IT card for a shared link (same idea as ShareCard.kt on the phone): logo, what is shared, and a padlock when the link has a password,
// otherwise a preview of the first file. "Copy card picture" puts the picture AND the link text on the clipboard, so a messenger paste sends both.
// Two switches in Settings > Link sharing: the card (cfg.ShareCardOn) and the short "Shared with MOVE IT" line before the link (cfg.ShareBrandOn).
public sealed partial class MainWindow
{
    string ShareText(string url) => cfg.ShareBrandOn ? "Shared with MOVE IT\n" + url : url;

    void ShareCard_Toggled(object s, RoutedEventArgs e) { if (loadingSettings) return; cfg.ShareCardOn = ShareCardSwitch.IsOn; SaveSettings(); }
    void ShareBrand_Toggled(object s, RoutedEventArgs e) { if (loadingSettings) return; cfg.ShareBrandOn = ShareBrandSwitch.IsOn; SaveSettings(); }

    async Task<bool> CopyShareCardAsync(string url)
    {
        var s = lshare; if (s == null) return false;
        Grid? card = null;
        try
        {
            long total = s.Items.Sum(i => i.Size); int n = s.Items.Count;
            string title = n == 1 ? System.IO.Path.GetFileName(s.Items[0].Path) : $"{n:N0} files";
            string hint = s.HasPassword ? "Password protected. Open the link to unlock." : "Open the link to download.";
            string host = url.Contains("://") ? url[(url.IndexOf("://") + 3)..] : url; int sl = host.IndexOf('/'); if (sl > 0) host = host[..sl];

            card = new Grid { Width = 1200, Height = 630, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-4000, 0, 0, 0),
                Background = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops = { new GradientStop { Color = Windows.UI.Color.FromArgb(255, 16, 17, 20), Offset = 0 }, new GradientStop { Color = Windows.UI.Color.FromArgb(255, 27, 36, 51), Offset = 1 } } },
                RequestedTheme = ElementTheme.Dark };
            var white = new SolidColorBrush(Microsoft.UI.Colors.White); var grey = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 174, 176, 181)); var blue = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 62, 145, 255));
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Margin = new Thickness(64, 52, 0, 0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
            head.Children.Add(new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/logo.png")), Width = 88, Height = 88 });
            head.Children.Add(new TextBlock { Text = "MOVE IT", FontSize = 40, FontWeight = Microsoft.UI.Text.FontWeights.Bold, CharacterSpacing = 120, Foreground = white, VerticalAlignment = VerticalAlignment.Center });
            card.Children.Add(head);
            var col = new StackPanel { Spacing = 12, Margin = new Thickness(64, 0, 0, 0), Width = 580, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock { Text = title, FontSize = 54, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = white, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.Wrap });
            col.Children.Add(new TextBlock { Text = (n > 1 ? $"{n:N0} files  \u2022  " : "") + CleanFmt.Bytes(total), FontSize = 34, Foreground = grey });
            col.Children.Add(new TextBlock { Text = hint, FontSize = 30, Foreground = blue, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 28, 0, 0) });
            card.Children.Add(col);
            card.Children.Add(new TextBlock { Text = host, FontSize = 28, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 124, 127, 134)), Margin = new Thickness(64, 0, 0, 52), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left });

            var panel = new Border { Width = 436, Height = 436, CornerRadius = new CornerRadius(44), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 35, 38, 44)), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(700, 120, 0, 0) };
            bool shown = false;
            if (!s.HasPassword)
            {
                try
                {
                    var f = await Windows.Storage.StorageFile.GetFileFromPathAsync(s.Items[0].Path);
                    using var th = await f.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 512);
                    if (th != null && th.Type == Windows.Storage.FileProperties.ThumbnailType.Image)
                    { var bi = new BitmapImage(); await bi.SetSourceAsync(th); panel.Child = new Image { Source = bi, Stretch = Stretch.UniformToFill }; shown = true; }
                }
                catch { }
            }
            if (!shown)
                panel.Child = new FontIcon { Glyph = s.HasPassword ? "\uE72E" : "\uE8A5", FontSize = 190, Foreground = blue, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            card.Children.Add(panel);

            RootGrid.Children.Add(card);
            await Task.Delay(250);                                     // let the layout and the picture load
            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(card, 1200, 630);
            var pixels = await rtb.GetPixelsAsync();
            var ms = new InMemoryRandomAccessStream();
            var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ms);
            enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)rtb.PixelWidth, (uint)rtb.PixelHeight, 96, 96, pixels.ToArray());
            await enc.FlushAsync();
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetBitmap(RandomAccessStreamReference.CreateFromStream(ms));
            dp.SetText(ShareText(url));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            return true;
        }
        catch { return false; }
        finally { if (card != null) { try { RootGrid.Children.Remove(card); } catch { } } }
    }
}
