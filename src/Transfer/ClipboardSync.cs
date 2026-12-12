using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace MoveIt;

// Phase 5: paired clipboard sync over the encrypted Local Chat session (frames and limits: ChatClip.cs, capability "clip1").
// Sending: Ctrl+Shift+V (inside Move It) or the tray menu. Both send ONLY when the person asks, never by watching the clipboard.
// Receiving: the clipboard is never changed by itself unless "Copy clipboard items from a paired device automatically" is on (off by default).
// Otherwise a notification (what and from whom, never the content) with a Copy button is shown.
public sealed partial class MainWindow
{
    readonly Dictionary<string, ClipItem> clipPending = new();   // only in memory, at most 5, emptied when copied
    readonly List<string> clipOrder = new();
    bool clipSyncBusy;

    void InitClipboardSync()
    {
        ChatEngine.ClipArrived += item => DispatcherQueue.TryEnqueue(() => _ = ClipArrivedAsync(item));
        Toasts.CopyClipRequested += id => DispatcherQueue.TryEnqueue(() => _ = CopyPendingClip(id));
    }

    void AutoClip_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.AutoReceiveClipboard = AutoClipSwitch.IsOn; SaveSettings();
    }

    async void ClipSend_Accel(KeyboardAccelerator a, KeyboardAcceleratorInvokedEventArgs e)
    {
        try
        {
            if (e.Handled) return;
            if (VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).Count > 0) return;
            var focused = FocusManager.GetFocusedElement(Content.XamlRoot);
            if (focused is TextBox || focused is PasswordBox || focused is RichEditBox || focused is AutoSuggestBox) return;   // in a text box Ctrl+Shift+V keeps its normal meaning
            e.Handled = true;
            await SendClipboardToPaired();
        }
        catch { }
    }

    static string ClipName(string peer)
    {
        var d = ChatDevices.Get(peer);
        return d == null ? "a paired device" : string.IsNullOrWhiteSpace(d.Nickname) ? d.Name : d.Nickname;
    }

    // feedback for a send the person asked for: a notification when possible (the window may be in the tray), otherwise a dialog
    async Task ClipFeedback(string title, string text)
    {
        if (Toasts.Ready) Toasts.ClipNote(title, text); else await Msg(title, text);
    }

    public async Task SendClipboardToPaired()
    {
        if (clipSyncBusy) return;
        clipSyncBusy = true;
        try
        {
            if (!cfg.ChatEnabled) { await ClipFeedback("Local Chat is off", "Turn Local Chat on to share the clipboard with a paired device."); return; }
            var targets = ChatEngine.ClipTargets();
            if (targets.Count == 0) { await ClipFeedback("No paired device connected", "Open Local Chat on both devices (or turn on background receiving), then try again. An older Move It cannot receive clipboard items."); return; }

            string kind; byte[] data;
            var view = Clipboard.GetContent();
            if (view.Contains(StandardDataFormats.Text))
            {
                var text = await view.GetTextAsync();
                data = System.Text.Encoding.UTF8.GetBytes(text); kind = "text";
                if (data.Length == 0) { await ClipFeedback("Clipboard is empty", "Copy some text or a picture first."); return; }
                if (data.Length > ClipWire.MaxText) { await ClipFeedback("Too big to send", "Text up to 32 KB can be sent this way. Use a chat file or Send for more."); return; }
            }
            else if (view.Contains(StandardDataFormats.Bitmap))
            {
                data = await ClipPictureBytesAsync(view); kind = "png";
                if (data.Length > ClipWire.MaxImage) { await ClipFeedback("Too big to send", "Pictures up to 5 MB can be sent this way. Use a chat file or Send for more."); return; }
            }
            else { await ClipFeedback("Nothing to send", "Only copied text or a copied picture can be sent. For files use Send."); return; }

            var target = targets.Count == 1 ? targets[0] : await PickClipTarget(targets);
            if (target == null) return;
            var name = string.IsNullOrWhiteSpace(target.Nickname) ? target.Name : target.Nickname;
            var err = await ChatEngine.SendClip(target.Id, kind, data);
            await ClipFeedback(err == null ? "Clipboard sent" : "Clipboard not sent", err == null ? (kind == "text" ? "Text" : "Picture") + " sent encrypted to " + name + ". It was not copied there unless that device allows it." : err);
        }
        catch (Exception ex) { await ClipFeedback("Clipboard not sent", ex.Message); }
        finally { clipSyncBusy = false; }
    }

    async Task<ChatDevice?> PickClipTarget(List<ChatDevice> targets)
    {
        var box = new ComboBox { MinWidth = 260, SelectedIndex = 0 };
        foreach (var t in targets) box.Items.Add(string.IsNullOrWhiteSpace(t.Nickname) ? t.Name : t.Nickname);
        var r = await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14), Title = "Send clipboard to", Content = box, PrimaryButtonText = "Send", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
        return r == ContentDialogResult.Primary && box.SelectedIndex >= 0 ? targets[box.SelectedIndex] : null;
    }

    static async Task<byte[]> ClipPictureBytesAsync(DataPackageView view)
    {
        using var source = await (await view.GetBitmapAsync()).OpenReadAsync();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(source);
        using var bitmap = await decoder.GetSoftwareBitmapAsync();
        using var ms = new InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, ms);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        ms.Seek(0);
        var buf = new Windows.Storage.Streams.Buffer((uint)ms.Size);
        await ms.ReadAsync(buf, buf.Capacity, InputStreamOptions.None);
        var bytes = new byte[buf.Length];
        DataReader.FromBuffer(buf).ReadBytes(bytes);
        return bytes;
    }

    async Task ClipArrivedAsync(ClipItem item)
    {
        var from = ClipName(item.Peer);
        var what = item.IsText ? $"Text, {item.Text.Length} characters" : "Picture";
        if (cfg.AutoReceiveClipboard && !ChatLockOn() && await SetClipboardFrom(item))
        {
            Toasts.ClipNote("Copied from " + from, what + " is now on your clipboard.");
            Array.Clear(item.Data);
            return;
        }
        clipPending[item.Id] = item; clipOrder.Add(item.Id);
        while (clipOrder.Count > 5) { if (clipPending.Remove(clipOrder[0], out var old)) Array.Clear(old.Data); clipOrder.RemoveAt(0); }
        if (Toasts.Ready) { Toasts.ClipArrived(from, what + ". Your clipboard was not changed.", item.Id); return; }
        if (await Confirm("Clipboard from " + from, what + ".\n\nCopy it to this laptop's clipboard now?", "Copy", "Not now")) await CopyPendingClip(item.Id);
    }

    async Task CopyPendingClip(string id)
    {
        if (!clipPending.Remove(id, out var item)) { Toasts.ClipNote("Nothing to copy", "That clipboard item expired. Ask the other device to send it again."); return; }
        clipOrder.Remove(id);
        var ok = await SetClipboardFrom(item);
        Array.Clear(item.Data);
        Toasts.ClipNote(ok ? "Copied" : "Could not copy", ok ? "It is on your clipboard. Paste it where you need it." : "The clipboard was busy. Ask the other device to send it again.");
    }

    static async Task<bool> SetClipboardFrom(ClipItem item)
    {
        try
        {
            var d = new DataPackage();
            if (item.IsText) d.SetText(item.Text);
            else
            {
                var ms = new InMemoryRandomAccessStream();
                var w = new DataWriter(ms); w.WriteBytes(item.Data); await w.StoreAsync(); w.DetachStream();
                ms.Seek(0);
                d.SetBitmap(RandomAccessStreamReference.CreateFromStream(ms));
            }
            Clipboard.SetContent(d);
            return true;
        }
        catch { return false; }
    }
}
