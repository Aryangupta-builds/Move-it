using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Settings page, Windows Settings layout: the list of sections on the left, ONLY the chosen section in a centred column on the right.
// The page width depends only on the window (never on the open section) and the section column has a fixed 12 px scrollbar gutter, so the list never moves. On a narrow window the list becomes a drop-down above the section. The sections themselves are in MainWindow.xaml (SecGeneral ... SecAbout).
public sealed partial class MainWindow
{
    bool settingsNavBusy;

    StackPanel[] SettingsSections() => new[] { SecGeneral, SecAppearance, SecConnection, SecTransfers, SecBackup, SecApps, SecSync, SecSystem, SecAbout };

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

    // ---- search. Reads every section (also the hidden ones), so new settings are found without a list to maintain.
    // The results are shown in place of the sections, and each result carries the REAL control: switch, drop-down, theme choice or button,
    // so a setting can be changed right there ("dark" -> Set to Dark; "show utilities" -> the switch). Words are understood by meaning
    // (see SearchText: "destination" finds "Default save folder"), typos are forgiven and the best match comes first.
    sealed class SettingEntry
    {
        public string Title = "", Caption = "", SectionName = "";
        public int Section;
        public FrameworkElement Target = null!;
        public ToggleSwitch? Toggle; public ComboBox? Combo; public RadioButtons? Radio; public Button? Action;
        public string[] T = Array.Empty<string>(), C = Array.Empty<string>(), S = Array.Empty<string>();
    }

    List<SettingEntry>? settingsIndex;
    List<SettingEntry> lastHits = new();
    readonly List<Action> searchCleanup = new();
    Action? searchEnter;

    List<SettingEntry> BuildSettingsIndex()
    {
        var list = new List<SettingEntry>();
        var all = SettingsSections();
        for (int i = 0; i < all.Length; i++)
        {
            int sec = i;
            var section = SetNavCombo.Items[i] as string ?? "";
            SettingEntry? Add(string? title, string? caption, FrameworkElement target)
            {
                title = title?.Trim();
                if (string.IsNullOrEmpty(title) || title.Length < 2) return null;
                var e = new SettingEntry { Title = title, Caption = caption?.Trim() ?? "", Section = sec, SectionName = section, Target = target };
                e.T = SearchText.Words(e.Title); e.C = SearchText.Words(e.Caption + " " + SettingsCatalog.WordsFor(e.Title)); e.S = SearchText.Words(section);   // Phase 2: catalog words for a REAL setting
                list.Add(e);
                return e;
            }
            void FindControls(UIElement? u, SettingEntry e)
            {
                switch (u)
                {
                    case ToggleSwitch ts: e.Toggle ??= ts; break;
                    case ComboBox cb: e.Combo ??= cb; break;
                    case RadioButtons rb: e.Radio ??= rb; break;
                    case Button bt when bt.Content is string: e.Action ??= bt; break;
                    case Panel p:
                        bool hasText = p.Children.OfType<TextBox>().Any();   // a text box with its own Save button: that is not a one-click action
                        foreach (var c in p.Children) if (!(hasText && c is Button)) FindControls(c, e);
                        break;
                }
            }
            // a settings card: texts on the left (column 0), the control on the right (column 1)
            bool TryCard(Border b, Grid g)
            {
                StackPanel? left = null; UIElement? right = null;
                foreach (var c in g.Children)
                {
                    if (c is not FrameworkElement fe) continue;
                    int col = Grid.GetColumn(fe);
                    if (col == 0 && left == null && c is StackPanel sp) left = sp;
                    else if (col == 1 && right == null) right = c;
                }
                if (left == null) return false;
                var texts = left.Children.OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                if (texts.Count == 0) return false;
                var e = Add(texts[0], texts.Count > 1 ? texts[1] : "", b);
                if (e != null) FindControls(right, e);
                return true;
            }
            void Walk(object? o)
            {
                switch (o)
                {
                    case ActionRow a: { var e = Add(a.Title, a.Caption, a); if (e != null) e.Action = a; break; }
                    case Border b when b.Child is Grid g && TryCard(b, g): break;
                    case Border b2: Walk(b2.Child); break;
                    case ToggleSwitch ts: { var e = Add(ts.Header as string, "", ts); if (e != null) e.Toggle = ts; break; }
                    case ComboBox cb: { var e = Add(cb.Header as string, "", cb); if (e != null) e.Combo = cb; break; }
                    case TextBlock t: if (t.Text.Length <= 70) Add(t.Text, "", t); break;   // a long paragraph is not a setting
                    case Panel p: foreach (var c in p.Children) Walk(c); break;
                    case Expander ex: Walk(ex.Header); Walk(ex.Content); break;
                    case Button btn when btn.Content is string s2 && s2.Length > 3: { var e = Add(s2, "", btn); if (e != null) e.Action = btn; break; }
                    case ContentControl cc: if (cc.Content is string str) Add(str, "", cc); else Walk(cc.Content); break;
                    case UserControl uc: Walk(uc.Content); break;
                }
            }
            Walk(all[i]);
        }
        // one setting can be reached twice (its card and its own text): keep the entry that has the control
        return list.GroupBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
                   .Select(g => g.OrderByDescending(e => e.Toggle != null || e.Combo != null || e.Radio != null || e.Action != null).First()).ToList();
    }

    void SetSearch_TextChanged(AutoSuggestBox box, AutoSuggestBoxTextChangedEventArgs e)
    {
        box.ItemsSource = null;   // no pop-up list: the results are shown below, with their controls
        RunSettingsSearch(box.Text);
    }

    void SetSearch_Submitted(AutoSuggestBox box, AutoSuggestBoxQuerySubmittedEventArgs e)
    {
        if (searchEnter != null) { searchEnter(); return; }
        var first = lastHits.FirstOrDefault();
        if (first != null) GoToSetting(first);
    }

    bool searchHooked;

    // Unsubscribes the Toggled / SelectionChanged handlers that the result cards put on the REAL settings controls (they would otherwise keep every card alive
    // and keep running for as long as the window lives).
    void ClearSearchHooks()
    {
        foreach (var c in searchCleanup) { try { c(); } catch { } }
        searchCleanup.Clear(); searchEnter = null; lastHits = new();
    }

    // called when the person leaves the Settings page with words still in the search box: the results go, the open section comes back
    void LeaveSettingsSearch()
    {
        ClearSearchHooks();
        if (SetSearch.Text.Length > 0) SetSearch.Text = "";   // RunSettingsSearch("") restores the open section
    }

    void RunSettingsSearch(string text)
    {
        if (!searchHooked) { searchHooked = true; SettingsPage.Unloaded += (_, _) => ClearSearchHooks(); }   // the page being torn down (window closing) is a leave too
        ClearSearchHooks();
        SetResults.Children.Clear();
        var q = SearchText.Parse(text);
        if (q.Hard.Length == 0 || text.Trim().Length < 2)
        {
            settingsIndex = null;
            SetResults.Visibility = Visibility.Collapsed;
            ShowSettingsSection(Math.Max(0, SetNav.SelectedIndex));
            return;
        }
        foreach (var sec in SettingsSections()) sec.Visibility = Visibility.Collapsed;
        SetResults.Visibility = Visibility.Visible;
        SetScroll?.ChangeView(null, 0, null, true);

        var index = settingsIndex ??= BuildSettingsIndex();
        List<SettingEntry> Rank(bool anyWord, int take) => index.Select(e => (e, s: SearchText.Score(q, e.T, e.C, e.S, anyWord)))
            .Where(x => x.s > 0).OrderByDescending(x => x.s).Select(x => x.e).Take(take).ToList();
        var hits = Rank(false, 8);
        if (hits.Count > 1)   // drop weak matches next to a strong one: they are noise
        {
            int top = SearchText.Score(q, hits[0].T, hits[0].C, hits[0].S);
            hits = hits.Where(h => SearchText.Score(q, h.T, h.C, h.S) * 100 >= top * 45).ToList();
        }
        bool loose = false;
        if (hits.Count == 0) { hits = Rank(true, 5); loose = hits.Count > 0; }   // nothing has every word: show the closest ones
        var help = HelpFor(text).Take(2).ToList();
        lastHits = hits;
        var res = Application.Current.Resources;

        if (hits.Count == 0 && help.Count == 0)
        {
            var none = new StackPanel { Spacing = 4, Padding = new Thickness(4, 8, 4, 8) };
            none.Children.Add(new TextBlock { Text = "Nothing found for \u201C" + text.Trim() + "\u201D", Style = (Style)res["MiSubhead"] });
            none.Children.Add(new TextBlock { Text = "Try one or two key words. Tap one to search for it:", Style = (Style)res["MiCaption"], TextWrapping = TextWrapping.Wrap });
            none.Children.Add(SuggestionChips());
            SetResults.Children.Add(none);
            return;
        }
        if (loose) SetResults.Children.Add(new TextBlock { Text = "No setting has all of these words. Closest ones:", Style = (Style)res["MiCaption"] });
        for (int i = 0; i < hits.Count; i++) SetResults.Children.Add(MakeSettingCard(hits[i], text, i == 0));
        if (help.Count > 0)
        {
            SetResults.Children.Add(new TextBlock { Text = "Help", Style = (Style)res["MiCaption"], Margin = new Thickness(2, 8, 0, 0) });
            foreach (var h in help) SetResults.Children.Add(MakeHelpCard(h));
            if (searchEnter == null && hits.Count == 0) searchEnter = () => GoHelp(help[0]);
        }
    }

    Border NewResultCard(out StackPanel left, out StackPanel right)
    {
        var res = Application.Current.Resources;
        var card = new Border { Style = (Style)res["SettingCard"] };
        var g = new Grid { ColumnSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(right, 1);
        g.Children.Add(left); g.Children.Add(right);
        card.Child = g;
        return card;
    }

    Border MakeHelpCard(Help h)
    {
        var res = Application.Current.Resources;
        var card = NewResultCard(out var left, out var right);
        left.Children.Add(new TextBlock { Text = h.Question, TextWrapping = TextWrapping.Wrap });
        left.Children.Add(new TextBlock { Text = h.Answer, Style = (Style)res["MiCaption"], TextWrapping = TextWrapping.Wrap });
        var open = new Button { Content = "Open", Style = (Style)res["MiButton"] };
        open.Click += (_, _) => GoHelp(h);
        right.Children.Add(open);
        return card;
    }

    Border MakeSettingCard(SettingEntry e, string text, bool first)
    {
        var res = Application.Current.Resources;
        var card = NewResultCard(out var left, out var right);
        left.Children.Add(new TextBlock { Text = e.Title, TextWrapping = TextWrapping.Wrap });
        if (e.Caption.Length > 0)
            left.Children.Add(new TextBlock { Text = e.Caption, Style = (Style)res["MiCaption"], TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis });
        var go = new HyperlinkButton { Content = e.SectionName + "  \u203A  Show in settings", Padding = new Thickness(0, 2, 0, 0), FontSize = 12 };
        go.Click += (_, _) => GoToSetting(e);
        left.Children.Add(go);

        if (e.Toggle is { } orig)
        {
            var copy = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, IsOn = orig.IsOn, IsEnabled = orig.IsEnabled, VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copy, e.Title);
            bool busy = false;
            copy.Toggled += (_, _) =>
            {
                if (busy) return;
                busy = true;
                try { orig.IsOn = copy.IsOn; } finally { busy = false; }
                if (copy.IsOn != orig.IsOn) { busy = true; try { copy.IsOn = orig.IsOn; } finally { busy = false; } }   // the setting refused the change: show the truth
            };
            RoutedEventHandler back = (_, _) => { if (busy) return; busy = true; try { copy.IsOn = orig.IsOn; } finally { busy = false; } };
            orig.Toggled += back; searchCleanup.Add(() => orig.Toggled -= back);
            right.Children.Add(copy);
        }
        else if (e.Combo is { } cbo && cbo.Items.Count > 0)
        {
            var opts = new List<string>();
            var copy = new ComboBox { MinWidth = 150, VerticalAlignment = VerticalAlignment.Center };
            foreach (var it in cbo.Items) { var t = it is ComboBoxItem ci ? ci.Content?.ToString() ?? "" : it?.ToString() ?? ""; opts.Add(t); copy.Items.Add(t); }
            copy.SelectedIndex = cbo.SelectedIndex;
            bool busy = false;
            copy.SelectionChanged += (_, _) =>
            {
                if (busy || copy.SelectedIndex < 0) return;
                busy = true;
                try { cbo.SelectedIndex = copy.SelectedIndex; } finally { busy = false; }
            };
            SelectionChangedEventHandler back = (_, _) => { if (busy) return; busy = true; try { copy.SelectedIndex = cbo.SelectedIndex; } finally { busy = false; } };
            cbo.SelectionChanged += back; searchCleanup.Add(() => cbo.SelectionChanged -= back);
            right.Children.Add(copy);
            AddOptionShortcut(right, opts, text, first, () => copy.SelectedIndex, i => copy.SelectedIndex = i);
        }
        else if (e.Radio is { } rbo && rbo.Items.Count > 0)
        {
            var opts = rbo.Items.Select(x => x?.ToString() ?? "").ToList();
            var copy = new RadioButtons { MaxColumns = 3, VerticalAlignment = VerticalAlignment.Center };
            foreach (var t in opts) copy.Items.Add(t);
            copy.SelectedIndex = rbo.SelectedIndex;
            bool busy = false;
            copy.SelectionChanged += (_, _) =>
            {
                if (busy || copy.SelectedIndex < 0) return;
                busy = true;
                try { rbo.SelectedIndex = copy.SelectedIndex; } finally { busy = false; }
            };
            SelectionChangedEventHandler back = (_, _) => { if (busy) return; busy = true; try { copy.SelectedIndex = rbo.SelectedIndex; } finally { busy = false; } };
            rbo.SelectionChanged += back; searchCleanup.Add(() => rbo.SelectionChanged -= back);
            right.Children.Add(copy);
            AddOptionShortcut(right, opts, text, first, () => copy.SelectedIndex, i => copy.SelectedIndex = i);
        }
        else if (e.Action is { } act)
        {
            var label = act is ActionRow ? "Open" : act.Content as string ?? "Open";
            var btn = new Button { Content = label, Style = (Style)res["MiButton"], IsEnabled = act.IsEnabled };
            btn.Click += (_, _) => InvokeSettingAction(act);
            right.Children.Add(btn);
        }
        else
        {
            var show = new Button { Content = "Show", Style = (Style)res["MiButton"] };
            show.Click += (_, _) => GoToSetting(e);
            right.Children.Add(show);
        }
        return card;
    }

    // Runs what the real button does. A bound command is executed directly. A Click handler cannot be called from code, and the UI Automation peer of
    // an element inside a Collapsed section (all of them while the results are shown) does not run it, so the owning section is shown for the length of the call only.
    void InvokeSettingAction(Button act)
    {
        if (act.Command is { } cmd) { try { if (cmd.CanExecute(act.CommandParameter)) cmd.Execute(act.CommandParameter); } catch { } return; }
        StackPanel? sec = null;
        for (DependencyObject? d = act; d != null && sec == null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d)) sec = Array.Find(SettingsSections(), s => ReferenceEquals(s, d));
        var was = sec?.Visibility ?? Visibility.Visible;
        try { if (sec != null) sec.Visibility = Visibility.Visible; new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(act).Invoke(); }
        catch { }
        finally { if (sec != null) sec.Visibility = was; }
    }

    // typed "dark": next to the theme choice a button "Set to Dark" (Enter does the same for the first result)
    void AddOptionShortcut(StackPanel right, List<string> options, string text, bool first, Func<int> current, Action<int> set)
    {
        int opt = MatchOption(options, text);
        if (opt < 0) return;
        bool already = current() == opt;
        var btn = new Button { Content = already ? "\u2713 " + options[opt] : "Set to " + options[opt], IsEnabled = !already };
        if (!already) btn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        btn.Click += (_, _) => { set(opt); btn.Content = "\u2713 " + options[opt]; btn.IsEnabled = false; };
        right.Children.Insert(0, btn);
        if (first && !already) searchEnter = () => { set(opt); btn.Content = "\u2713 " + options[opt]; btn.IsEnabled = false; };
    }

    static int MatchOption(List<string> options, string text)
    {
        var skip = new HashSet<string> { "mode", "theme", "turn", "setting", "settings", "change", "enable", "disable", "show", "hide", "option", "options", "the", "set" };
        var toks = text.ToLowerInvariant().Split(new[] { ' ', ',', '.', '-', '/', ':', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 3 && !skip.Contains(t)).ToArray();
        if (toks.Length == 0) return -1;
        for (int i = 0; i < options.Count; i++)
        {
            var ot = options[i].ToLowerInvariant().Split(new[] { ' ', '-', '(', ')', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (toks.Any(t => ot.Any(o => o == t || (t.Length >= 4 && o.StartsWith(t, StringComparison.Ordinal))))) return i;
        }
        return -1;
    }

    // Phase 2: tappable example searches. They only fill the search box; the search itself is the normal one.
    WrapRow SuggestionChips()
    {
        var row = new WrapRow();
        foreach (var word in SettingsCatalog.Suggestions())
        {
            var chip = new Button { Content = word, Style = (Style)Application.Current.Resources["MiButton"], Padding = new Thickness(12, 4, 12, 4), CornerRadius = new CornerRadius(14) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, "Search for " + word);
            chip.Click += (_, _) => { SetSearch.Text = word; SetSearch.Focus(FocusState.Programmatic); };
            row.Children.Add(chip);
        }
        return row;
    }

    void GoToSetting(SettingEntry e)
    {
        SetSearch.Text = "";   // clears the results and shows the open section again ...
        ShowSettingsSection(e.Section);   // ... then the section of the setting
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { try { e.Target.StartBringIntoView(); } catch { } });
    }

    void GoHelp(Help h)
    {
        SetSearch.Text = "";
        ShowPage(HomePage);
        DispatcherQueue.TryEnqueue(() => h.Open());
    }
}
