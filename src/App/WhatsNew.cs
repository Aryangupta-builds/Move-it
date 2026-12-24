using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// "What's new": shown once after an update (never on a fresh install), and again from Settings > About.
// To announce a release, add an entry for its version at the TOP of ReleaseNotes.All. A version without an entry shows nothing by itself.
public static class ReleaseNotes
{
    public sealed record Note(string Version, string[] Items);

    public static readonly Note[] All =
    {
        new("2.0.0", new[]
        {
            "Automatic resume keeps going while a transfer makes progress, so a shaky link no longer stops a big transfer after 5 drops.",
            "Sending to a phone now shows the time left, based on the speed of the last few seconds.",
            "When another laptop asks to send you files you can tick \"Don't ask again\". Settings > Transfers can forget them.",
            "Settings > About has What's new and Send feedback.",
            "The send list now clears after a finished transfer. If something was not sent, it stays so you can try again.",
            "When something does not work, Move It now says why in everyday words.",
            "The Microsoft Store edition now has Share with MOVE IT in the right-click menu too.",
            "Install and restore apps has a one-tap Automatic choice next to picking apps yourself.",
            "Complete migration is simpler: everything is already ticked and there is one summary before it starts.",
            "Every pop-up and drop-down menu has the same rounded look and follows your theme.",
            "Settings > About: Report a problem is one box, and the GitHub page has its own button, Open on GitHub.",
            "Go Global is one tap. When Move It does not know a way to reach the device yet, it tells you in one sentence and the address box is behind Options..."
        })
    };

    public static Note? For(string version) => All.FirstOrDefault(n => n.Version == version);
}

public sealed partial class MainWindow
{
    public const string IssuesUrl = "https://github.com/Aryangupta-builds/Move-it/issues";
    public const string FeedbackMail = "moveitwindows@gmail.com";

    // Called once when the window is loaded.
    async Task WhatsNewOnStart()
    {
        try
        {
            if (!cfg.SetupDone) { cfg.LastSeenVersion = AppInfo.Version; SaveSettings(); return; }   // a fresh install: nothing is new
            if (cfg.LastSeenVersion == AppInfo.Version) return;
            if (ReleaseNotes.For(AppInfo.Version) == null) { cfg.LastSeenVersion = AppInfo.Version; SaveSettings(); return; }
            await Task.Delay(1500);
            if (Sending || rxReceiving || dialogOpen) return;   // not now: it is shown at the next start
            await ShowWhatsNew(ReleaseNotes.For(AppInfo.Version)!);
            cfg.LastSeenVersion = AppInfo.Version; SaveSettings();
        }
        catch { }
    }

    async Task ShowWhatsNew(ReleaseNotes.Note note)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        try
        {
            var list = new StackPanel { Spacing = 8 };
            foreach (var item in note.Items) list.Children.Add(new TextBlock { Text = "\u2022  " + item, TextWrapping = TextWrapping.Wrap });
            await new MiDialog
            {
                Title = "What's new in Move It " + note.Version, Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = list, MaxHeight = 360 }, CloseButtonText = "OK",
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
        }
        finally { dialogOpen = false; }
    }

    async void WhatsNew_Click(object s, RoutedEventArgs e)
    {
        var note = ReleaseNotes.For(AppInfo.Version) ?? ReleaseNotes.All[0];
        await ShowWhatsNew(note);
    }

    // The mail opens in the person's own mail program: nothing is sent by Move It. Only the version and the Windows version are filled in.
    async void Feedback_Click(object s, RoutedEventArgs e)
    {
        try
        {
            string body = "What happened, or what would you like?\r\n\r\n\r\n---\r\nMove It " + AppInfo.Version + "\r\nWindows " + Environment.OSVersion.Version;
            var uri = new Uri("mailto:" + FeedbackMail + "?subject=" + Uri.EscapeDataString("Move It feedback (" + AppInfo.Version + ")") + "&body=" + Uri.EscapeDataString(body));
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
        catch { await Msg("Could not open the mail program", "Write to " + FeedbackMail + " instead."); }
    }

    async void Issues_Click(object s, RoutedEventArgs e)
    {
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri(IssuesUrl)); } catch { }
    }
}
