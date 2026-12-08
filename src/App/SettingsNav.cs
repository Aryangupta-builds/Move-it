using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Settings page, Windows Settings layout: the list of sections on the left, ONLY the chosen section in a centred column on the right.
// The page width depends only on the window (never on the open section) and the section column has a fixed 12 px scrollbar gutter, so the list never moves. On a narrow window the list becomes a drop-down above the section. The sections themselves are in MainWindow.xaml (SecGeneral ... SecAbout).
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
        // a new section always starts at its top (a shorter section would otherwise keep the old scroll offset)
        SetScroll?.ChangeView(null, 0, null, true);
        settingsNavBusy = true;
        try { if (SetNav.SelectedIndex != index) SetNav.SelectedIndex = index; if (SetNavCombo.SelectedIndex != index) SetNavCombo.SelectedIndex = index; }
        finally { settingsNavBusy = false; }
    }

    void SetNav_Changed(object s, SelectionChangedEventArgs e) { if (!settingsNavBusy) ShowSettingsSection(SetNav.SelectedIndex); }
    void SetNavCombo_Changed(object s, SelectionChangedEventArgs e) { if (!settingsNavBusy) ShowSettingsSection(SetNavCombo.SelectedIndex); }

    // The section column gets an explicit width. With Stretch + MaxWidth its position followed the text of the open section and the right edge was cut off.
    void SetScroll_SizeChanged(object s, SizeChangedEventArgs e)
    {
        if (SetColumn != null) SetColumn.Width = Math.Max(0, Math.Min(760, e.NewSize.Width - 24));
    }

    // called by ApplyLayout: below 760 px wide the list of sections is replaced by a drop-down
    void ApplySettingsLayout(bool narrow)
    {
        SetNavPane.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        SetNavCol.Width = narrow ? new GridLength(0) : new GridLength(236);
        SetNavCombo.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
    }
}
