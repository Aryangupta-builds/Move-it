using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Phase 9, second half: "Windows Firewall" (More features > Connection) and the one flow that every "Allow Move It in Windows Firewall" button uses
// (first-run step, cable screen, share link card). The rules and words are in FirewallInfo.cs and FirewallRun.cs. Nothing is changed before the person
// confirmed a preview; Windows then asks for administrator permission once. Normal tool page, dialogs and buttons of the app: no new look.
public sealed partial class MainWindow
{
    static string FwOn(bool? b) => b == true ? "on" : b == false ? "off" : "not reported";

    /// preview, a public-network tick box (off), one question, the change, the read-back. null = the person said no (or a dialog was already open).
    async Task<FirewallResult?> FirewallAllowFlow()
    {
        if (dialogOpen) return null;
        var before = await Task.Run(FirewallReader.Read);
        string program = Environment.ProcessPath ?? "";
        var plan = FirewallChange.PlanAllow(before, program, false);
        if (!plan.Changes) return new(true, plan.NothingToDo, before);   // already allowed, firewall off or no usable program path: no administrator question

        var panel = new StackPanel { Spacing = 8, MinWidth = 460 };
        panel.Children.Add(DiskText("This is what Move It will do:", true));
        int n = 1; foreach (var t in plan.Steps) panel.Children.Add(DiskText($"{n++}. {t}"));
        foreach (var w in plan.Warnings) panel.Children.Add(DiskText(w, false, Res("WarnBrush")));
        var pub = new CheckBox { Content = "Also allow on public networks (cafés, hotels). Less safe. Leave this off at home." };
        panel.Children.Add(pub);
        panel.Children.Add(DiskText("Windows will ask for administrator permission once. If you say no, nothing is changed."));
        if (await DiskDialog(DiskBox("Allow Move It in Windows Firewall?", panel, "Allow", "Cancel", true)) != ContentDialogResult.Primary) return null;
        bool allowPublic = pub.IsChecked == true;
        return await DiskBusy("Allowing Move It", () => FirewallRunner.AllowAsync(allowPublic));
    }

    /// lists the rules that will go (only Move It's own), one question, the removal, the read-back
    async Task<FirewallResult?> FirewallRemoveFlow(FirewallInfo info)
    {
        if (dialogOpen) return null;
        var panel = new StackPanel { Spacing = 8, MinWidth = 460 };
        panel.Children.Add(DiskText("Move It will remove only its own firewall rules:", true));
        foreach (var r in info.Rules) panel.Children.Add(DiskText(FirewallChange.RuleLine(r), false, null, 0.85));
        panel.Children.Add(DiskText("Other programs' rules are not touched. Without a rule, Windows may block your phone and other laptops from reaching Move It until you allow it again.", false, Res("WarnBrush")));
        panel.Children.Add(DiskText("Windows will ask for administrator permission once. If you say no, nothing is changed."));
        if (await DiskDialog(DiskBox("Remove Move It's firewall rules?", panel, "Remove", "Cancel", true)) != ContentDialogResult.Primary) return null;
        return await DiskBusy("Removing Move It's rules", () => FirewallRunner.RemoveAsync());
    }

    async void FirewallTool_Click(object s, RoutedEventArgs e) => await RunTool(async () =>
    {
        if (dialogOpen) return;
        var host = new StackPanel { Spacing = 12 };
        FirewallInfo info = new(false, null, null, null, Array.Empty<FwRuleInfo>());
        bool loading = false;
        void Draw(string? note)
        {
            host.Children.Clear();
            host.Children.Add(DiskText("This is what Windows Firewall says about Move It now. Move It only reads it on this page. A change needs your OK after a preview, and Windows asks for administrator permission once."));
            var card = new StackPanel { Spacing = 4 };
            card.Children.Add(DiskText(FirewallPlan.Headline(FirewallPlan.Status(info, Environment.ProcessPath ?? "")), true));
            if (info.Read) card.Children.Add(DiskText($"Windows Firewall: private networks {FwOn(info.PrivateOn)}, public networks {FwOn(info.PublicOn)}, domain networks {FwOn(info.DomainOn)}", false, null, 0.85));
            host.Children.Add(SoftCard(card));
            if (info.Rules.Count > 0)
            {
                var rules = new StackPanel { Spacing = 6 };
                rules.Children.Add(DiskText("Move It's own rules", true));
                foreach (var r in info.Rules) rules.Children.Add(DiskText(FirewallChange.RuleLine(r), false, FirewallPlan.IsBroad(r) ? Res("WarnBrush") : null, 0.85));
                if (info.Rules.Any(FirewallPlan.IsBroad)) rules.Children.Add(DiskText("A rule above is open to every address. \"Allow Move It\" replaces it with a local-network rule.", false, Res("WarnBrush")));
                host.Children.Add(SoftCard(rules));
            }
            bool allowed = StoreEdition.Allows(StoreFeature.FirewallRule);
            if (!allowed) host.Children.Add(DiskText(StoreEdition.Explain(StoreFeature.FirewallRule)));
            var allow = new Button { Content = "Allow Move It…", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = allowed }; ToolStyle(allow, true);
            var remove = new Button { Content = "Remove Move It's rules…", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = allowed && info.Read && info.Rules.Count > 0 }; ToolStyle(remove);
            var refresh = new Button { Content = "Refresh", HorizontalAlignment = HorizontalAlignment.Stretch }; ToolStyle(refresh);
            allow.Click += async (_, _) => { if (dialogOpen || loading) return; var r = await FirewallAllowFlow(); await Reload(r?.Message); };
            remove.Click += async (_, _) => { if (dialogOpen || loading) return; var r = await FirewallRemoveFlow(info); await Reload(r?.Message); };
            refresh.Click += async (_, _) => { if (dialogOpen || loading) return; await Reload(null); };
            host.Children.Add(allow); host.Children.Add(remove); host.Children.Add(refresh);
            if (!string.IsNullOrEmpty(note)) host.Children.Add(DiskText(note));
        }
        async Task Reload(string? note)
        {
            if (loading) return;
            loading = true;
            host.Children.Clear();
            host.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { new ProgressRing { IsActive = true, Width = 24, Height = 24 }, new TextBlock { Text = "Reading Windows Firewall…", VerticalAlignment = VerticalAlignment.Center } } });
            try { info = await Task.Run(FirewallReader.Read); }
            catch (Exception) { info = new(false, null, null, null, Array.Empty<FwRuleInfo>()); }
            loading = false;
            Draw(note);
        }
        await ShowToolPage("Windows Firewall", host, opened: () => { _ = Reload(null); });
    });
}
