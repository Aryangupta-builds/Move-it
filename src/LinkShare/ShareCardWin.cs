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
    // cfg.BrandingOn (Settings > General > "MOVE IT branding") controls the "Shared with MOVE IT" text line AND the MOVE IT logo, name and footer on the card picture. The card itself is always offered.
    string ShareText(string url) => cfg.BrandingOn ? "Shared with MOVE IT\n" + url : url;

    void ShareBrand_Toggled(object s, RoutedEventArgs e) { if (loadingSettings) return; cfg.BrandingOn = ShareBrandSwitch.IsOn; LinkShare.Branding = cfg.BrandingOn; SaveSettings(); }

    async Task<bool> CopyShareCardAsync(string url, bool withLink = true)
    {
        var s = lshare; if (s == null) return false;
        Canvas? stage = null;
        try
        {
            // 9:16 card in the website's light or dark look, following the app's theme. Same positions as ShareCard.kt on the phone.
            long total = s.Items.Sum(i => i.Size); int n = s.Items.Count; bool locked = s.HasPassword;
            string first = System.IO.Path.GetFileName(s.Items[0].Path);
            string host = url.Contains("://") ? url[(url.IndexOf("://") + 3)..] : url; int sl = host.IndexOf('/'); if (sl > 0) host = host[..sl];
            bool local = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

            static Windows.UI.Color C(uint v) => Windows.UI.Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
            static SolidColorBrush F(uint v) => new(C(v));
            static LinearGradientBrush G(double x, double y, params (uint c, double o)[] stops)
            {
                var g = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(x, y) };
                foreach (var (c, o) in stops) g.GradientStops.Add(new GradientStop { Color = C(c), Offset = o });
                return g;
            }
            bool dark = RootGrid.ActualTheme == ElementTheme.Dark;      // Settings theme; "system" resolves to what is on screen
            uint Pick(uint light, uint night) => dark ? night : light;
            var card = new Canvas { Width = 1080, Height = 1920, RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
                Background = G(0, 1, (Pick(0xFFE4ECFD, 0xFF131A2E), 0), (Pick(0xFFEFEAFB, 0xFF17132A), 0.18), (Pick(0xFFF5F6FA, 0xFF09090B), 0.42), (Pick(0xFFF5F6FA, 0xFF09090B), 1)) };
            void Put(FrameworkElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); card.Children.Add(e); }
            void Line(string text, double y, double size, Brush brush, bool bold = false, double x = 112, double w = 856) =>
                Put(new TextBlock { Text = text, Width = w, FontSize = size, Foreground = brush, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal }, x, y);
            var ink = F(Pick(0xFF0E1120, 0xFFF2F2F4)); var muted = F(Pick(0xFF5F6577, 0xFF9191A0));
            var ink2 = F(Pick(0xFF41475A, 0xFFB9B9C2)); uint blue = Pick(0xFF2563EB, 0xFF4F8DFF);

            if (cfg.BrandingOn)   // branding off: no MOVE IT logo or name on the card
            {
                var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
                brand.Children.Add(new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/logo.png")), Width = 96, Height = 96 });
                brand.Children.Add(new TextBlock { Text = "MOVE IT", FontSize = 46, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
                var headBox = new Grid { Width = 1080 }; brand.HorizontalAlignment = HorizontalAlignment.Center; headBox.Children.Add(brand);
                Put(headBox, 0, 80);
            }
            Line(n == 1 ? "A file for you" : $"{n:N0} files for you", 214, 76, G(1, 0, (blue, 0), (0xFF8B5CF6, 0.55), (0xFFF43F5E, 1)), true, 60, 960);

            // white card: preview (or padlock) + name + size; below it the QR code and the link, so the picture alone is enough to open the files
            Put(new Border { Width = 936, Height = 800, CornerRadius = new CornerRadius(48), Background = F(Pick(0xFFFFFFFF, 0xFF121215)), BorderBrush = F(Pick(0x120E1120, 0x1AFFFFFF)), BorderThickness = new Thickness(2) }, 72, 340);
            bool list = n > 1 && !locked;                              // a locked link never lists its file names
            double ph = list ? 400 : 500;
            var panel = new Border { Width = 856, Height = ph, CornerRadius = new CornerRadius(28), Background = F(Pick(0xFFF0F2F7, 0xFF1B1B20)) };
            bool shown = false;
            if (!locked)
            {
                try
                {
                    var f = await Windows.Storage.StorageFile.GetFileFromPathAsync(s.Items[0].Path);
                    using var th = await f.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 1024);
                    if (th != null && th.Type == Windows.Storage.FileProperties.ThumbnailType.Image)
                    { var bi = new BitmapImage(); await bi.SetSourceAsync(th); panel.Child = new Image { Source = bi, Stretch = Stretch.Uniform, Margin = new Thickness(20) }; shown = true; }   // whole file, never cropped
                }
                catch { }
            }
            if (!shown)
                panel.Child = new FontIcon { Glyph = locked ? "\uE72E" : "\uE8A5", FontSize = 200, Foreground = F(blue), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Put(panel, 112, 380);

            string title = n == 1 ? first : $"{n:N0} files";
            Line(title, list ? 800 : 900, 48, ink, true);
            Line(CleanFmt.Bytes(total), list ? 862 : 962, 34, muted);
            if (list)
            {
                int rows = n > 3 ? 2 : n;
                for (int i = 0; i < rows; i++) Line(System.IO.Path.GetFileName(s.Items[i].Path) + "   " + CleanFmt.Bytes(s.Items[i].Size), 930 + i * 52, 30, ink2);
                if (n > 3) Line($"and {n - 2:N0} more", 1040, 30, muted);
            }

            // QR code (white tile: scans in light and dark) with the words next to it
            try
            {
                var qpng = await LogoQr.PngAsync(url, 8);
                var qms = new InMemoryRandomAccessStream(); await qms.WriteAsync(qpng.AsBuffer()); qms.Seek(0);
                var qbi = new BitmapImage(); await qbi.SetSourceAsync(qms);
                Put(new Border { Width = 420, Height = 420, CornerRadius = new CornerRadius(36), Background = F(0xFFFFFFFF), BorderBrush = F(Pick(0x1F0E1120, 0x33FFFFFF)), BorderThickness = new Thickness(2),
                    Child = new Image { Source = qbi, Margin = new Thickness(20), Stretch = Stretch.Uniform } }, 100, 1190);
            }
            catch { }
            Line("Scan the QR code", 1280, 42, ink, true, 560, 440);
            Line(locked ? "then enter the password" : "or open the link below", 1346, 32, muted, false, 560, 440);
            Line(local ? "Same Wi-Fi only" : "Works in any browser", 1410, 30, ink2, false, 560, 440);

            // the link itself, attached under the card
            Put(new Border { Width = 856, Height = 100, CornerRadius = new CornerRadius(50), Background = ink }, 112, 1670);
            Line(url.Contains("://") ? url[(url.IndexOf("://") + 3)..] : url, 1698, 30, F(Pick(0xFFFFFFFF, 0xFF09090B)), true, 140, 800);
            if (cfg.BrandingOn) Line("Shared with MOVE IT", 1830, 28, muted);

            stage = new Canvas { Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };   // a Canvas does not clip a card taller than the window
            Canvas.SetLeft(card, -4000); stage.Children.Add(card);

            RootGrid.Children.Add(stage);
            await Task.Delay(250);                                     // let the layout and the picture load
            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(card, 1080, 1920);
            var pixels = await rtb.GetPixelsAsync();
            var ms = new InMemoryRandomAccessStream();
            var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ms);
            enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)rtb.PixelWidth, (uint)rtb.PixelHeight, 96, 96, pixels.ToArray());
            await enc.FlushAsync();
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetBitmap(RandomAccessStreamReference.CreateFromStream(ms));
            if (withLink) dp.SetText(ShareText(url));   // "QR card" form: the picture alone
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            return true;
        }
        catch { return false; }
        finally { if (stage != null) { try { RootGrid.Children.Remove(stage); } catch { } } }
    }
}
