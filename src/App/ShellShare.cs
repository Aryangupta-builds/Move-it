using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// "Send to > Move It" in File Explorer. Explorer starts MoveIt.exe with the chosen paths. If Move It already runs,
// the new process hands the paths to it over a pipe that only this Windows user can open. Nothing is sent by itself.
static class ShellShare
{
    static string PipeName => "MoveIt.Share." + Process.GetCurrentProcess().SessionId;

    public static string[] Paths(string[] args) =>
        args.Skip(1).Where(a => Path.IsPathFullyQualified(a) && !a.StartsWith(@"\\.\") && (File.Exists(a) || Directory.Exists(a))).ToArray();

    public static void Forward(string[] paths)
    {
        try
        {
            using var p = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            p.Connect(3000);
            JsonSerializer.Serialize(p, paths);
        }
        catch { }   // the window is still brought to the front; the person can drag the files in
    }

    public static void Listen(MainWindow w) => _ = Task.Run(async () =>
    {
        while (true)
        {
            try
            {
                using var p = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await p.WaitForConnectionAsync();
                using var limit = new CancellationTokenSource(5000);
                var got = await JsonSerializer.DeserializeAsync<string[]>(p, cancellationToken: limit.Token);
                var paths = Paths(new[] { "" }.Concat(got ?? Array.Empty<string>()).ToArray());
                if (paths.Length > 0) w.DispatcherQueue.TryEnqueue(() => w.QueueShared(paths));
            }
            catch { await Task.Delay(500); }
        }
    });
}

public sealed partial class MainWindow
{
    readonly List<string> sharedPaths = new();
    bool askingShared;
    Action<IReadOnlyList<string>>? phoneAdd;   // set while the PC to Phone page is open

    public async void QueueShared(IReadOnlyList<string> paths)
    {
        try
        {
            ShowFromTray();
            if (phoneAdd != null) { phoneAdd(paths); return; }
            sharedPaths.AddRange(paths);
            if (askingShared) return;   // the open question covers these files too
            askingShared = true;
            for (int i = 0; i < 100 && RootGrid.XamlRoot == null; i++) await Task.Delay(100);   // first launch: the window is still loading
            if (Sending) { sharedPaths.Clear(); await Msg("A transfer is running", "Send these files after it finishes."); return; }
            if (dialogOpen)   // another Move It page or question is in the way
            {
                sharedPaths.Clear();
                await new ContentDialog { Title = "Close the current page first", Content = "Then use Send to > Move It again.", CloseButtonText = "OK", XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
                return;
            }
            dialogOpen = true;
            ContentDialogResult answer;
            try { answer = await new ContentDialog
            {
                Title = $"Send {sharedPaths.Count} item(s)", Content = "Which device receives them?",
                PrimaryButtonText = "Windows laptop", SecondaryButtonText = "Android phone", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary, XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync(); }
            finally { dialogOpen = false; }
            if (answer == ContentDialogResult.Primary)
            {
                ModeRadio.SelectedIndex = 1;   // several files and folders
                foreach (var p in sharedPaths) AddItem(p, Directory.Exists(p));
                RefreshItemsUi();
                sharedPaths.Clear();
                if (targetIp.Length > 0 && current == SendPage) ResetSendView();   // a laptop is already connected
                else TxToLaptop_Click(this, new RoutedEventArgs());
            }
            else if (answer == ContentDialogResult.Secondary) TxToPhone_Click(this, new RoutedEventArgs());   // the page takes sharedPaths
            else sharedPaths.Clear();
        }
        catch (Exception) { sharedPaths.Clear(); await Msg("Could not add the files", "Close the open message and try again, or drag the files into Move It."); }
        finally { askingShared = false; }
    }
}
