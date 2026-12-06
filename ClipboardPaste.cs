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
            // the cursor is in a text box (password, e-mail, address...): normal text paste, not files
            var focused = FocusManager.GetFocusedElement(Content.XamlRoot);
            if (focused is TextBox || focused is PasswordBox || focused is RichEditBox || focused is AutoSuggestBox) return;

            Func<IReadOnlyList<Windows.Storage.IStorageItem>, Task>? sink = null;
            if (current == SharePage && lshare == null) sink = SharePasteAsync;
            else if (current == ToolPage) sink = toolPaste;
            if (sink == null) return;

            var view = Clipboard.GetContent();
            if (!view.Contains(StandardDataFormats.StorageItems)) return;   // text or an image was copied, not files
            e.Handled = true;   // set before the first await
            var items = await view.GetStorageItemsAsync();
            if (items.Count > 0) await sink(items);
        }
        catch { /* the clipboard can be busy or hold a file that is not on the disk: nothing is added and the page stays as it was */ }
    }
}
