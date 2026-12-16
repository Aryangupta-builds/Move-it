using System.Threading.Tasks;
using System.IO;
using System.Collections.Generic;
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace MoveIt;

// Ctrl+V: files or folders that were copied (or cut) in File Explorer are added to the page that is open, the same way as drag and drop.
// Works on: Share with a link, Send files to Android, Back up files. On every other page Ctrl+V does nothing.
// A cut file is only copied: the original stays where it is (Move It never deletes anything).
public sealed partial class MainWindow
{
    // set by a tool page while it is open (ShowToolPage runs it when the page opens, CloseToolPage clears it)
    Func<IReadOnlyList<Windows.Storage.IStorageItem>, Task>? toolPaste;

    Task SharePasteAsync(IReadOnlyList<Windows.Storage.IStorageItem> items)
    {
        foreach (var si in items) ShareAdd(si.Path);   // ShareAdd skips an empty path and a file that is already in the list
        if (current == SharePage) RenderSharePick();
        return Task.CompletedTask;
    }

    async void Paste_Accel(KeyboardAccelerator a, KeyboardAcceleratorInvokedEventArgs e)
    {
        try
        {
            // a dialog or a drop-down is open: leave Ctrl+V to it
            if (VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).Count > 0) return;
            var view = Clipboard.GetContent();
            // in a text box, copied text is pasted as text; files and pictures are still taken
            var focused = FocusManager.GetFocusedElement(Content.XamlRoot);
            if ((focused is TextBox || focused is PasswordBox || focused is RichEditBox || focused is AutoSuggestBox) && view.Contains(StandardDataFormats.Text)) return;

            bool files = view.Contains(StandardDataFormats.StorageItems), picture = view.Contains(StandardDataFormats.Bitmap);
            if (!files && !picture) return;
            if (current == ToolPage && chatPastePeer != null && chatPasteBox is { IsLoaded: true, ActualWidth: > 0 }) { e.Handled = true; await ChatPasteAsync(chatPastePeer, view); return; }
            if (current == SharePage && lshare != null) { e.Handled = true; Toasts.Notify("Already sharing", "Stop sharing to add more files."); return; }
            Func<IReadOnlyList<Windows.Storage.IStorageItem>, Task>? sink = current == SharePage ? SharePasteAsync : current == ExplorerPage ? ExPasteAsync : current == SendPickPage ? SendPickPasteAsync : current == ToolPage ? toolPaste : null;
            if (sink == null) return;
            e.Handled = true;   // set before the first await

            // copied files win: some programs also put a picture of the same file on the clipboard
            IReadOnlyList<Windows.Storage.IStorageItem> items = files ? await view.GetStorageItemsAsync()
                : new List<Windows.Storage.IStorageItem> { await Windows.Storage.StorageFile.GetFileFromPathAsync(await SavePastedPictureAsync(view)) };
            if (items.Count == 0) return;
            await sink(items);
            Toasts.Notify("Pasted", !files ? "Added 1 screenshot" : items.Count == 1 ? "Added 1 item" : $"Added {items.Count} items");
        }
        catch { Toasts.Notify("Could not paste", "The clipboard was busy or could not be read. Copy again and retry."); }
    }

    static bool pasteExitHooked;

    // the open chat's message box, and the device it sends to
    FrameworkElement? chatPasteBox; string? chatPastePeer; bool chatPasting;

    // a pasted picture or copied files in a chat: shown first, sent only after "Send"
    async Task ChatPasteAsync(string peer, DataPackageView view)
    {
        if (chatPasting) return;
        chatPasting = true;
        try
        {
            var paths = new List<string>();
            string? picture = null;
            if (view.Contains(StandardDataFormats.StorageItems))
                foreach (var item in await view.GetStorageItemsAsync()) { if (!string.IsNullOrEmpty(item.Path)) paths.Add(item.Path); }
            else paths.Add(picture = await SavePastedPictureAsync(view));
            if (paths.Count == 0) return;

            var body = new StackPanel { Spacing = 8 };
            if (picture != null) body.Children.Add(new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(picture)), MaxHeight = 320, MaxWidth = 420 });
            foreach (var p in paths.GetRange(0, Math.Min(8, paths.Count))) body.Children.Add(new TextBlock { Text = Path.GetFileName(p), TextWrapping = TextWrapping.Wrap });
            if (paths.Count > 8) body.Children.Add(new TextBlock { Text = $"and {paths.Count - 8} more" });
            var answer = await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = "Send to this chat?", Content = body, PrimaryButtonText = "Send", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            if (answer == ContentDialogResult.Primary) await OfferChatFiles(peer, paths);
        }
        finally { chatPasting = false; }
    }

    static async Task<string> SavePastedPictureAsync(DataPackageView view)
    {
        var dir = Path.Combine(Path.GetTempPath(), "MoveIt", "Pasted");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir))
            try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(old) > TimeSpan.FromHours(24)) File.Delete(old); } catch { }
        if (!pasteExitHooked)
        {
            pasteExitHooked = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(dir, true); } catch { } };
        }
        var path = Path.Combine(dir, $"Screenshot {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(dir, $"Screenshot {DateTime.Now:yyyy-MM-dd HH-mm-ss} ({n}).png");
        using var source = await (await view.GetBitmapAsync()).OpenReadAsync();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(source);
        using var bitmap = await decoder.GetSoftwareBitmapAsync();
        using var file = File.Create(path);
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, file.AsRandomAccessStream());
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        return path;
    }
}
