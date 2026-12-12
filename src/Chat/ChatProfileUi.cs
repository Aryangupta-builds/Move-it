using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace MoveIt;

// Local Chat, your own profile (Phase 6b): Settings > Local Chat. A name and a small photo that every paired device shows for this laptop. They go out only over the encrypted chat
// connection (ChatProfiles / the "prof" frame). The photo is cut to a square and made small (at most 40 KB) here, before it is saved or sent, and it can be removed again.
public sealed partial class MainWindow
{
    bool chatProfileBuilt;
    Border? chatProfileAvatarHost;
    TextBox? chatProfileName;
    TextBlock? chatProfileNote;
    Button? chatProfileRemove;

    /// builds the "Your profile" card once; every time the section is opened it shows the saved profile
    void ChatProfileEnsureCard()
    {
        if (!chatProfileBuilt)
        {
            chatProfileBuilt = true;
            chatProfileAvatarHost = new Border { Width = 72, Height = 72, VerticalAlignment = VerticalAlignment.Top };
            chatProfileName = new TextBox { Header = "Your name in chats", PlaceholderText = "For example: Aryan's laptop", MaxLength = ChatProfiles.MaxName, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(chatProfileName, "Your name in chats");
            var choose = new Button { Content = "Choose photo…", Style = ChatRes("MiButton") };
            choose.Click += async (_, _) => { try { await ChatProfilePickPhoto(); } catch (Exception ex) { await Msg("Photo not used", ex.Message); } };
            chatProfileRemove = new Button { Content = "Remove photo", Style = ChatRes("MiButton") };
            chatProfileRemove.Click += (_, _) => ChatProfileSave("");
            var save = new Button { Content = "Save name", Style = ChatRes("MiPrimaryButton") };
            save.Click += (_, _) => ChatProfileSave(null);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(choose); buttons.Children.Add(chatProfileRemove); buttons.Children.Add(save);
            chatProfileNote = new TextBlock { Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap };

            var side = new StackPanel { Spacing = 10 };
            side.Children.Add(new TextBlock { Text = "Your profile", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            side.Children.Add(new TextBlock { Text = "Paired devices show this name and photo for this laptop. They are sent only over the encrypted chat connection, together with the kind of device (a laptop), so the other device shows the right icon. A nickname that someone sets for you on their device always wins there.", Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
            side.Children.Add(chatProfileName);
            side.Children.Add(buttons);
            side.Children.Add(chatProfileNote);
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(chatProfileAvatarHost, 0); Grid.SetColumn(side, 1);
            row.Children.Add(chatProfileAvatarHost); row.Children.Add(side);
            SecChat.Children.Add(new Border { Style = (Style)Application.Current.Resources["SettingCard"], Child = row });
        }
        ChatProfileShow(null);
    }

    void ChatProfileShow(string? status)
    {
        var o = ChatProfiles.Own();
        chatProfileName!.Text = o.Name;
        chatProfileAvatarHost!.Child = ChatAvatar(o.Name.Length > 0 ? o.Name : "This laptop", 72, own: true);
        chatProfileRemove!.Visibility = o.Photo.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        chatProfileNote!.Text = status ?? "";
    }

    /// photo: null = keep the photo, "" = remove it, else a small JPEG (base64). Saves the name too, then tells the connected devices.
    void ChatProfileSave(string? photo)
    {
        try
        {
            ChatProfiles.SetOwn(chatProfileName!.Text, photo);
            ChatEngine.SendProfileToAll();
            ChatProfileShow("Saved. Connected devices get it now; the others get it the next time they connect.");
        }
        catch (Exception ex) { _ = Msg("Profile not saved", ex.Message); }
    }

    async Task ChatProfilePickPhoto()
    {
        var p = Init(new FileOpenPicker());
        foreach (var e in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp" }) p.FileTypeFilter.Add(e);
        if (await p.PickSingleFileAsync() is not { } f) return;
        string? b64 = null;
        try { var jpeg = await ChatMakeAvatarJpeg(f); if (jpeg != null) b64 = Convert.ToBase64String(jpeg); } catch { }
        if (b64 == null) { await Msg("Photo not used", "This picture could not be read or made small enough. Try another one."); return; }
        ChatProfileSave(b64);
    }

    /// the middle square of the picture as a small JPEG (256, then smaller until it is at most 40 KB). null = it did not work.
    static async Task<byte[]?> ChatMakeAvatarJpeg(StorageFile f)
    {
        using var src = await f.OpenReadAsync();
        var dec = await BitmapDecoder.CreateAsync(src);
        uint w = dec.PixelWidth, h = dec.PixelHeight, side = Math.Min(w, h);
        if (side == 0) return null;
        foreach (var (size, quality) in new[] { (256u, 0.85f), (192u, 0.8f), (128u, 0.75f), (96u, 0.7f) })
        {
            var tr = new BitmapTransform
            {
                Bounds = new BitmapBounds { X = (w - side) / 2, Y = (h - side) / 2, Width = side, Height = side },
                ScaledWidth = size, ScaledHeight = size, InterpolationMode = BitmapInterpolationMode.Fant
            };
            var pix = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, tr, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            using var ms = new InMemoryRandomAccessStream();
            var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, ms, new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single) } });
            enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, size, size, 96, 96, pix.DetachPixelData());
            await enc.FlushAsync();
            if (ms.Size > ChatProfiles.MaxPhotoBytes) continue;
            var bytes = new byte[ms.Size];
            using var rd = new DataReader(ms.GetInputStreamAt(0));
            await rd.LoadAsync((uint)ms.Size);
            rd.ReadBytes(bytes);
            return bytes;
        }
        return null;
    }
}
