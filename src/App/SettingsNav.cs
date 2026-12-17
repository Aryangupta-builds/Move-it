using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Settings page, Windows Settings layout: the list of sections on the left, ONLY the chosen section in a centred column on the right.
// The page width depends only on the window (never on the open section) and the section column has a fixed 12 px scrollbar gutter, so the list never moves. On a narrow window the list becomes a drop-down above the section. The sections themselves are in MainWindow.xaml (SecGeneral ... SecAbout).
public sealed partial class MainWindow
{
    bool settingsNavBusy;

    StackPanel[] SettingsSections() => new[] { SecGeneral, SecAppearance, SecConnection, SecTransfers, SecBackup, SecApps, SecChat, SecAbout };

    void ShowSettingsSection(int index)
    {
        var all = SettingsSections();
        // SelectedIndex="0" in XAML can raise SelectionChanged while InitializeComponent is still building the page:
        // the sections do not exist yet then, and touching them stops the window from opening (XamlParseException).
        if (SetNav == null || SetNavCombo == null || Array.Exists(all, x => x == null)) return;
        if (index < 0 || index >= all.Length) index = 0;
        if (all[index] == SecChat) { try { ChatProfileEnsureCard(); } catch { } }   // Local Chat section: your profile (Phase 6b)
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

    // ---- search: reads the texts of every section (also the hidden ones), so new settings are found without a list to maintain
    sealed record SettingHit(string Label, string Words, int Section, FrameworkElement? Target, Action? Open = null)
    {
        public override string ToString() => Label;
    }

    List<SettingHit> FindSettings(string query)
    {
        var hits = new List<SettingHit>();
        var words = SearchText.Words(query);
        if (words.Length == 0) return hits;
        var all = SettingsSections();
        for (int i = 0; i < all.Length; i++)
        {
            var section = SetNavCombo.Items[i] as string ?? "";
            void Add(string? title, string? more, FrameworkElement el)
            {
                if (string.IsNullOrWhiteSpace(title)) return;
                var text = title + " " + more + " " + section;
                if (SearchText.Matches(words, text))
                    hits.Add(new SettingHit(title + "  \u203A  " + section, text, i, el));
            }
            void Walk(object? o)
            {
                switch (o)
                {
                    case ActionRow a: Add(a.Title, a.Caption, a); break;
                    case TextBlock t: Add(t.Text, "", t); break;
                    case ToggleSwitch ts: Add(ts.Header as string, "", ts); Walk(ts.Header as UIElement); break;
                    case ComboBox cb: Add(cb.Header as string, "", cb); break;
                    case Panel p: foreach (var c in p.Children) Walk(c); break;
                    case Border b: Walk(b.Child); break;
                    case Expander ex: Walk(ex.Header); Walk(ex.Content); break;
                    case ContentControl cc: if (cc.Content is string str) Add(str, "", cc); else Walk(cc.Content); break;
                    case UserControl uc: Walk(uc.Content); break;
                }
            }
            Walk(all[i]);
        }
        var help = HelpFor(query).Take(3).Select(h => new SettingHit("Help: " + h.Question + "  \u203A  " + h.Answer, "", -1, null, h.Open));
        return help.Concat(hits.DistinctBy(h => h.Label)).Take(12).ToList();
    }

    void SetSearch_TextChanged(AutoSuggestBox box, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) {
            var found = FindSettings(box.Text);
            if (found.Count == 0 && box.Text.Trim().Length > 0) found.Add(new SettingHit("No results", "", -1, null));
            box.ItemsSource = found;
        }
    }

    void SetSearch_Submitted(AutoSuggestBox box, AutoSuggestBoxQuerySubmittedEventArgs e)
    {
        var hit = e.ChosenSuggestion as SettingHit ?? FindSettings(box.Text).FirstOrDefault();
        if (hit == null) return;
        if (hit.Open != null) { ShowPage(HomePage); DispatcherQueue.TryEnqueue(() => hit.Open()); return; }
        if (hit.Target == null) return;
        ShowSettingsSection(hit.Section);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => hit.Target.StartBringIntoView());
    }
}
