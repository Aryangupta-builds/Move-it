using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Settings page, Windows Settings layout: the list of sections on the left, ONLY the chosen section in a centred column on the right.
// On a narrow window the list becomes a drop-down above the section. The sections themselves are in MainWindow.xaml (SecGeneral ... SecAbout).
public sealed partial class MainWindow
{
    bool settingsNavBusy;

    StackPanel[] SettingsSections() => new[] { SecGeneral, SecAppearance, SecConnection, SecTransfers, SecCleanup, SecBackup, SecApps, SecSync, SecLink, SecAbout };

    void ShowSettingsSection(int index)
    {
        var all = SettingsSections();
        // SelectedIndex="0" in XAML can raise SelectionChanged while InitializeComponent is still building the page:
        // the sections do not exist yet then, and touching them stops the window from opening (XamlParseException).
        if (SetNav == null || SetNavCombo == null || Array.Exists(all, x => x == null)) return;
        if (index < 0 || index >= all.Length) index = 0;
        for (int i = 0; i < all.Length; i++) all[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        settingsNavBusy = true;
        try { if (SetNav.SelectedIndex != index) SetNav.SelectedIndex = index; if (SetNavCombo.SelectedIndex != index) SetNavCombo.SelectedIndex = index; }
        finally { settingsNavBusy = false; }
    }

    void SetNav_Changed(object s, SelectionChangedEventArgs e) { if (!settingsNavBusy) ShowSettingsSection(SetNav.SelectedIndex); }
    void SetNavCombo_Changed(object s, SelectionChangedEventArgs e) { if (!settingsNavBusy) ShowSettingsSection(SetNavCombo.SelectedIndex); }

    // called by ApplyLayout: below 760 px wide the list of sections is replaced by a drop-down
    void ApplySettingsLayout(bool narrow)
    {
        SetNavPane.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        SetNavCol.Width = narrow ? new GridLength(0) : new GridLength(236);
        SetNavCombo.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
    }
}
