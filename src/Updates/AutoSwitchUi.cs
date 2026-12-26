using System;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;

namespace MoveIt;

// Remembers the two "Update my ... automatically" switches in Settings > Apps and accounts.
public static class AutoSwitchPrefs
{
    static readonly string Store = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "autoswitch.json");

    public sealed class Data { public bool Apps { get; set; } public bool Drivers { get; set; } }

    public static Data Load()
    {
        try { return File.Exists(Store) ? JsonSerializer.Deserialize(File.ReadAllText(Store), AppJson.Default.AutoSwitchData) ?? new() : new(); }
        catch { return new(); }
    }
    public static void Save(Data d)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(Store)!); File.WriteAllText(Store, JsonSerializer.Serialize(d, AppJson.Default.AutoSwitchData)); }
        catch { }
    }
}

public sealed partial class MainWindow
{
    // Wired in XAML: Toggled="AutoSwitch_Toggled" on AutoAppsSwitch and AutoDriversSwitch
    void AutoSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        AutoSwitchPrefs.Save(new AutoSwitchPrefs.Data { Apps = AutoAppsSwitch.IsOn, Drivers = AutoDriversSwitch.IsOn });
    }

    // Call this from RefreshSettingsUi() (inside the loadingSettings = true ... false block)
    void LoadAutoSwitches()
    {
        var d = AutoSwitchPrefs.Load();
        AutoAppsSwitch.IsOn = d.Apps; AutoDriversSwitch.IsOn = d.Drivers;
    }
}
