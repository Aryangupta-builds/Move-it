using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// The approved list of things a search result may do, the page context, and the inline controls.
public sealed partial class MainWindow
{
    // An action only OPENS a page or tool. Anything that changes the PC is previewed and confirmed inside that tool.
    Dictionary<string, Action> SearchActions()
    {
        var d = new Dictionary<string, Action>
        {
            ["send"] = () => OpenSendIntent(),
            ["receive"] = () => OpenReceiveRadar(),
            ["sharelink"] = () => TxShareLink_Click(this, null!),
            ["junk"] = () => JunkClean_Click(this, null!),
            ["storage"] = () => StorageManager_Click(this, null!),
            ["backup"] = () => DriveBackup_Click(this, null!),
            ["restore"] = () => BackupRestore_Click(this, null!),
            ["links"] = () => Links_Click(this, null!),
            ["settings"] = () => OpenSettingsAt(0),
            ["history"] = () => OpenHistory_Click(this, null!),
        };
        if (StoreEdition.Allows(StoreFeature.Hibernation)) d["hibernation"] = () => Hibernation_Click(this, null!);
        if (StoreEdition.Allows(StoreFeature.FirewallRule)) d["firewall"] = () => FirewallTool_Click(this, null!);
        if (StoreEdition.Allows(StoreFeature.AppUpdater)) d["appupdates"] = () => AppUpdates_Click(this, null!);
        if (StoreEdition.Allows(StoreFeature.DriverScan)) d["drivers"] = () => DriverUpdates_Click(this, null!);
        return d;
    }

    string SearchContext()
    {
        if (current == SendPage || current == SendIntentPage || current == SendPickPage || current == TxChoosePage
            || current == RxChoosePage || current == RxRadarPage || current == RxPage || current == ScanPage) return "transfer";
        if (current != ToolPage) return "";
        var t = ToolTitle.Text.ToLowerInvariant();
        if (t.Contains("back") || t.Contains("restore")) return "backup";
        if (t.Contains("updat")) return "updater";
        if (t.Contains("connection") || t.Contains("firewall")) return "transfer";
        return "";
    }

    // The control beside a setting. It drives the REAL control on the Settings page, so saving and refusals work exactly as there.
    FrameworkElement? SearchInline(string actionId, Action themeChanged)
    {
        if (actionId == "theme")
        {
            var box = new ComboBox { MinWidth = 110, VerticalAlignment = VerticalAlignment.Center };
            foreach (var t in new[] { "System", "Light", "Dark" }) box.Items.Add(t);
            box.SelectedIndex = ThemeRadio.SelectedIndex;
            AutomationProperties.SetName(box, "Theme");
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex < 0) return;
                // same steps as Theme_Changed; a RadioButtons that was never shown may not raise its event
                cfg.Theme = box.SelectedIndex == 1 ? "Light" : box.SelectedIndex == 2 ? "Dark" : "Default";
                ApplyTheme(cfg.Theme); SaveSettings(); RefreshSettingsUi(); themeChanged();
            };
            return box;
        }
        var real = actionId switch { "notify" => NoteDoneSwitch, "startup" => StartupSwitch, "tray" => TraySwitch, _ => null };
        if (real == null) return null;
        var copy = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, IsOn = real.IsOn, IsEnabled = real.IsEnabled, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(copy, actionId == "notify" ? "Notify me when a transfer finishes" : actionId == "startup" ? "Start with Windows" : "Keep in the system tray");
        bool busy = false;
        copy.Toggled += (_, _) =>
        {
            if (busy) return;
            busy = true;
            try { real.IsOn = copy.IsOn; copy.IsOn = real.IsOn; }   // if the setting refused the change, show the truth
            finally { busy = false; }
        };
        return copy;
    }
}
