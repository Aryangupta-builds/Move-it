using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Tools (Clean junk, Storage manager, Organize a folder, Send files to a phone) open as a normal page INSIDE the app, not as a pop-up box.
// ShowToolPage() puts the tool's panel on ToolPage and waits until the user presses Close or Back; then it returns to the page the user came from.
public sealed partial class MainWindow
{
    TaskCompletionSource? toolTcs;
    Action? toolOnClose;
    Grid? toolReturn;

    async Task ShowToolPage(string title, FrameworkElement content, Action? opened = null, Action? onClose = null)
    {
        toolTcs = new TaskCompletionSource(); toolOnClose = onClose;
        if (current != ToolPage) toolReturn = current;
        ToolTitle.Text = title; ToolHost.Content = content;
        ShowPage(ToolPage);
        try { opened?.Invoke(); } catch { }
        await toolTcs.Task;
    }

    void CloseToolPage()
    {
        var t = toolTcs; toolTcs = null;
        try { toolOnClose?.Invoke(); } catch { }
        toolOnClose = null; ToolHost.Content = null;
        ShowPage(toolReturn ?? SettingsPage); toolReturn = null;
        t?.TrySetResult();
    }

    void ToolClose_Click(object s, RoutedEventArgs e) => CloseToolPage();
}
