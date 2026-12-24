using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
namespace MoveIt;

public sealed partial class MainWindow
{
    async void ReportProblem_Click(object s, RoutedEventArgs e)
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 140, MaxLength = 3000, PlaceholderText = "What went wrong?" };
        AutomationProperties.SetName(box, "What went wrong");
        // the privacy line always stays; the progress words go in their own line under it
        var privacy = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.8, FontSize = 12, Text = "Your text, the app and Windows version and the last problem type are posted publicly. Do not write names, passwords or phone numbers. Nothing is sent until you press Send." };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Polite);
        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        panel.Children.Add(box); panel.Children.Add(privacy); panel.Children.Add(note);
        var dlg = new MiDialog { Title = "Report a problem", Content = panel, PrimaryButtonText = "Send", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot };
        dlg.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;   // stay open, so the typed text is never lost
            if (box.Text.Trim().Length < 5) { note.Text = "Please describe the problem first."; return; }
            if (ProblemReport.Endpoint.Length == 0) { note.Text = "Reporting is not set up in this build yet."; return; }
            var wait = args.GetDeferral();
            dlg.IsPrimaryButtonEnabled = false; note.Text = "Sending...";
            try
            {
                string log = "";
                try { log = File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "crash.log")); }
                catch { }
                var json = JsonSerializer.Serialize(new { text = box.Text.Trim(), version = typeof(App).Assembly.GetName().Version?.ToString(3), os = Environment.OSVersion.VersionString, error = ProblemReport.Summarize(log) });
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                using var reply = await http.PostAsync(ProblemReport.Endpoint, new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json"));
                reply.EnsureSuccessStatusCode();
                note.Text = "Sent. Thank you!"; box.IsReadOnly = true; dlg.CloseButtonText = "Close";
            }
            catch { note.Text = "Could not send. Check your internet and try again."; dlg.IsPrimaryButtonEnabled = true; }
            wait.Complete();
        };
        try { await dlg.ShowAsync(); } catch { }   // another dialog is already open
    }
}
