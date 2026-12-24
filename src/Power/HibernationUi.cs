using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Phase 8: "Hibernation" (More features > Drives and disks). One page: what Windows says now (on / off, the hibernation file, Fast Startup), and one
// button that asks for the opposite after a preview. The rules and words are in Hibernation.cs. Move It never changes the setting before the person
// confirmed; Windows then asks for administrator permission once. The page uses the normal tool page, dialogs and buttons of the app: no new look.
public sealed partial class MainWindow
{
    async void Hibernation_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        var host = new StackPanel { Spacing = 12 };
        HibernationInfo info = new(false, false, 0, null);
        bool loading = false;
        void Draw(string? note)
        {
            host.Children.Clear();
            host.Children.Add(DiskText("This is what Windows says about hibernation on this laptop now. Move It only reads it on this page. A change needs your OK after a preview, and Windows asks for administrator permission once."));
            var card = new StackPanel { Spacing = 4 };
            card.Children.Add(DiskText(HibernationPlan.Headline(info), true));
            if (info.Read)
            {
                card.Children.Add(DiskText(HibernationPlan.FileLine(info), false, null, 0.85));
                card.Children.Add(DiskText(HibernationPlan.FastStartupLine(info), false, null, 0.85));
                card.Children.Add(DiskText(HibernationPlan.SupportLine(info), false, null, 0.85));
            }
            host.Children.Add(SoftCard(card));
            bool allowed = StoreEdition.Allows(StoreFeature.Hibernation);
            if (!allowed) host.Children.Add(DiskText(StoreEdition.Explain(StoreFeature.Hibernation)));
            bool turnOn = !info.On;   // the one change that would do something
            var change = new Button { Content = turnOn ? "Turn on hibernation…" : "Turn off hibernation…", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = allowed && HibernationPlan.CanRequest(turnOn, info) }; ToolStyle(change, true);
            var refresh = new Button { Content = "Refresh", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(refresh);
            change.Click += async (_, _) => { if (dialogOpen || loading) return; var n = await HibernationFlow(info, turnOn); await Reload(n); };
            refresh.Click += async (_, _) => { if (dialogOpen || loading) return; await Reload(null); };
            host.Children.Add(change); host.Children.Add(refresh);
            host.Children.Add(DiskText("Fast Startup itself is a separate Windows setting: Control Panel > Power Options > Choose what the power buttons do.", false, null, 0.7));
            if (!string.IsNullOrEmpty(note)) host.Children.Add(DiskText(note));
        }
        async Task Reload(string? note)
        {
            if (loading) return;
            loading = true;
            host.Children.Clear();
            host.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { new ProgressRing { IsActive = true, Width = 24, Height = 24 }, new TextBlock { Text = "Reading the setting…", VerticalAlignment = VerticalAlignment.Center } } });
            try { info = await Task.Run(HibernationReader.Read); }
            catch (Exception) { info = new(false, false, 0, null); }
            loading = false;
            Draw(note);
        }
        await ShowToolPage("Hibernation", host, opened: () => { _ = Reload(null); });
    });

    /// preview, one question, the change, the read-back. Returns the sentence to show on the page (null: the person said no).
    async Task<string?> HibernationFlow(HibernationInfo info, bool turnOn)
    {
        var panel = new StackPanel { Spacing = 8, MinWidth = 440 };
        panel.Children.Add(DiskText("This is what Move It will do:", true));
        int n = 1; foreach (var t in HibernationPlan.Steps(turnOn, info)) panel.Children.Add(DiskText($"{n++}. {t}"));
        panel.Children.Add(DiskText("Windows will ask for administrator permission once. If you say no, nothing is changed."));
        foreach (var w in HibernationPlan.Warnings(turnOn, info)) panel.Children.Add(DiskText(w, false, Res("WarnBrush")));
        if (await DiskDialog(DiskBox(turnOn ? "Turn on hibernation?" : "Turn off hibernation?", panel, turnOn ? "Turn on" : "Turn off", "Cancel", true)) != ContentDialogResult.Primary) return null;
        var r = await DiskBusy(turnOn ? "Turning on hibernation" : "Turning off hibernation", () => HibernationRunner.SetAsync(turnOn));
        return r.Message;
    }
}
