using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;

namespace MoveIt;

// A phone on the same network tapped this laptop in its "Laptops nearby" list: ask the person here once (Allow / Deny)
// instead of typing a code or scanning a QR code. Called by WebShare for the /pair request.
public sealed partial class MainWindow
{
    bool pairDialogOpen;
    long lastWake, trayTipAt;

    // live progress in the notification-area (tray) icon tooltip, at most once per second
    void TrayProgress(string what, Prog p)
    {
        try
        {
            long now = Environment.TickCount64; if (now - trayTipAt < 1000 && p.Done < p.Total) return; trayTipAt = now;
            double pct = p.Total <= 0 ? 0 : 100.0 * p.Done / p.Total;
            string t = $"Move It: {what} {pct:0}%" + (p.Count > 0 ? $" - file {p.Index} of {p.Count}" : "") + $" - {Fmt(p.Done)} of {Fmt(p.Total)}";
            DispatcherQueue.TryEnqueue(() => tray?.SetTip(t));
            if (p.Total > 0 && p.Done >= p.Total) Toasts.Done("Transfer finished", $"{Fmt(p.Total)} received");
            else if (p.Total > 0)
                Toasts.Progress("Move It: " + what, pct / 100.0, $"{pct:0}%", Toasts.ShowFile ? (p.File ?? "") : "");
        }
        catch { }
    }

    // a phone tapped this laptop in "Laptops nearby" while MOVE IT was open on another page: open the right receive page by itself.
    // Never when something else is running, and at most once every 5 seconds.
    void WakeFor(string kind)
    {
        try
        {
            long now = Environment.TickCount64; if (now - lastWake < 5000) return; lastWake = now;
            // allowed from any normal page, but never during setup, while something is moving, or when a receive session is already open
            if (current == SetupPage || current == MigrationPage) return;
            bool leaveMigration = current == AndroidPage && kind != "all";   // an idle "complete migration" page gives way to "share some files"
            if (rxReceiving || Sending || queueRunning || aTransfer || (web != null && !leaveMigration)) return;
            if (kind == "all") { ShowPage(AndroidPage); StartAndroid(); } else StartReceiving(true);
        }
        catch { }
    }

    // ONE gate for both questions (laptop receive and phone pairing): they share the same full-window popup, so only one may be open at a time.
    // Another question or dialog is open: wait for it (up to ~50 s, or until ct is cancelled) instead of answering No. Everything here runs on the UI thread,
    // so nothing can slip in between the check and the flag. true = the caller owns the gate and must set pairDialogOpen = false when it is done.
    async Task<bool> EnterPromptGateAsync(CancellationToken ct = default)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(TimeSpan.FromSeconds(50));
        try { while (pairDialogOpen || dialogOpen) await Task.Delay(250, wait.Token); }
        catch (OperationCanceledException) { return false; }
        pairDialogOpen = true;
        return true;
    }

    // laptop to laptop: the sender passed the pairing code, now the person here decides (Allow / Deny). Asked once per sender while receiving.
    Task<bool> AskReceiveAsync(string who, int count, long total)
    {
        var tcs = new TaskCompletionSource<bool>();
        RxSessionAsk(tcs.Task);   // the Receive radar's record: awaiting approval, then the answer
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (IsTrustedSender(who)) { tcs.TrySetResult(true); return; }   // allowed before with "Don't ask again" (Settings > Transfers can forget it)
            if (!await EnterPromptGateAsync()) { tcs.TrySetResult(false); return; }
            try
            {
                var remember = new CheckBox { Content = $"Don't ask again for {who}", HorizontalAlignment = HorizontalAlignment.Center };
                bool ok = await ReceivePrompt(true, who, count, total, null, "Only allow it if it is your laptop.", remember);
                if (ok && remember.IsChecked == true) TrustSender(who);
                tcs.TrySetResult(ok);
            }
            catch { tcs.TrySetResult(false); }
            finally { pairDialogOpen = false; }
        });
        return tcs.Task;
    }

    Task<bool> AskPairAsync(string who, string ip)
    {
        if (PhoneFindTookIt(ip)) return Task.FromResult(true);   // the person tapped this very phone in the list a moment ago: asking again would be a repeat
        var tcs = new TaskCompletionSource<bool>();
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (!await EnterPromptGateAsync()) { tcs.TrySetResult(false); return; }
            try
            {
                // the ONE question of the receive flow, asked before the phone gets the pairing code (what it will send is not known yet, so no count / size)
                tcs.TrySetResult(await ReceivePrompt(false, who, 0, 0, null, "Only allow it if it is your phone or tablet.", null));
            }
            catch { tcs.TrySetResult(false); }
            finally { pairDialogOpen = false; }
        });
        return tcs.Task;
    }

    Grid? allowWait;
    CancellationTokenSource? allowWaitCts;

    // After Allow the popup stays as a plain waiting screen until the transfer view is ready, so the QR page never shows through.
    // Same card as the question: the sender's icon with a green tick, "Allowed", a spinner and Cancel.
    void HoldAfterAllow(Grid overlay, StackPanel panel, string who, bool? windows)
    {
        CloseAllowWait();
        allowWait = overlay;
        panel.Children.Clear();
        panel.Children.Add(PromptAvatar(windows, true));
        panel.Children.Add(new TextBlock { Text = "Allowed", FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });
        panel.Children.Add(new TextBlock { Text = $"Starting the transfer from {who}\u2026", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.8 });
        panel.Children.Add(new ProgressRing { IsActive = true, Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 6) });
        var cancel = new Button { Content = "Cancel", MinWidth = 160, Height = 46, CornerRadius = new CornerRadius(23), HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["MiButton"] };
        cancel.Click += (_, _) => { CloseAllowWait(); StopAll(); RxSessionCancel(); ShowPage(HomePage); };
        panel.Children.Add(cancel);
        allowWaitCts = new CancellationTokenSource();
        _ = AllowWaitTimeoutAsync(overlay, allowWaitCts.Token);
    }

    // the waiting screen never stays longer than 30 s; closing it earlier cancels this. Runs on the UI thread (started from a click), so no dispatcher hop is needed.
    async Task AllowWaitTimeoutAsync(Grid overlay, CancellationToken ct)
    {
        try { await Task.Delay(30000, ct); }
        catch (OperationCanceledException) { return; }
        if (allowWait == overlay) CloseAllowWait();
    }

    void CloseAllowWait()
    {
        allowWaitCts?.Cancel(); allowWaitCts?.Dispose(); allowWaitCts = null;
        if (allowWait != null) RootGrid.Children.Remove(allowWait);
        allowWait = null;
    }

    // the round icon of the sender's platform (laptop / phone / unknown device); check = the green "allowed" tick
    FrameworkElement PromptAvatar(bool? windows, bool check)
    {
        var res = Application.Current.Resources;
        string glyph = windows == true ? "\uE7F8" : windows == false ? "\uE8EA" : "\uE7F4";
        string brush = windows == true ? "TileAmber" : windows == false ? "TileTeal" : "TileViolet";
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var g = new Grid { Width = 84, Height = 84, HorizontalAlignment = HorizontalAlignment.Center };
        g.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(42), Background = (Brush)res[brush],
            Child = new FontIcon { Glyph = glyph, FontSize = 38, Foreground = white, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        if (check)
            g.Children.Add(new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = (Brush)res["TileGreen"],
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -4, -4),
                Child = new FontIcon { Glyph = "\uE73E", FontSize = 16, Foreground = white, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            });
        return g;
    }

    // THE one question of the receive flow: "Receive files?" with Deny / Allow. Centered glass card on the solid theme background (the page behind never shows through).
    // who = the sender's name; count / total only when they are known (0 = not shown: a phone that has not chosen files yet); firstName = optional; warning = one safety line;
    // extra = optional control under the warning (the "Don't ask again" box). windows: true laptop, false phone / tablet, null unknown.
    Task<bool> ReceivePrompt(bool? windows, string who, int count, long total, string? firstName, string warning, UIElement? extra)
    {
        var done = new TaskCompletionSource<bool>();
        var res = Application.Current.Resources;
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(34, 34, 34, 28) };
        var card = new Border
        {
            Style = (Style)res["GlassCard"], Padding = new Thickness(0), CornerRadius = new CornerRadius(32), MaxWidth = 480,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20), Child = panel
        };
        // Looks like the home screen (same background colour, pure black with OLED on) but fully solid: the page behind never shows through.
        var solid = RootGrid.Background is SolidColorBrush sb ? Windows.UI.Color.FromArgb(255, sb.Color.R, sb.Color.G, sb.Color.B) : Windows.UI.Color.FromArgb(255, 16, 17, 20);
        var overlay = new Grid { Background = new SolidColorBrush(solid) };
        var soft = new SolidColorBrush(Windows.UI.Color.FromArgb(0x1E, 128, 128, 128));   // readable on the light and the dark theme

        Border Stat(string label, string value)
        {
            var sp = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(ATb(label, "MiCaption", 1, false));
            sp.Children.Add(new TextBlock { Text = value, FontSize = 21, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            return new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(12, 14, 12, 14), Background = soft, Child = sp };
        }

        panel.Children.Add(PromptAvatar(windows, false));
        var cap = ATb("INCOMING FILES", "MiCaption", 0.8, false); cap.CharacterSpacing = 140; cap.HorizontalAlignment = HorizontalAlignment.Center; cap.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; cap.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(cap);
        panel.Children.Add(new TextBlock { Text = "Receive files?", FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        var who2 = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.85 };
        who2.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = who, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        who2.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = " wants to send files to this laptop." });
        panel.Children.Add(who2);
        if (count > 0 || total > 0)
        {
            var stats = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 8, 0, 0) };
            stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var f = Stat("Files", count.ToString("N0")); var t = Stat("Total size", Fmt(total)); Grid.SetColumn(t, 1);
            stats.Children.Add(f); stats.Children.Add(t);
            panel.Children.Add(stats);
        }
        if (!string.IsNullOrEmpty(firstName)) panel.Children.Add(new TextBlock { Text = "First file: " + firstName, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Opacity = 0.7, FontSize = 12 });
        // one safety line in an amber chip
        var warn = new Grid { ColumnSpacing = 10, Padding = new Thickness(14, 11, 14, 11), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 245, 158, 11)) };
        warn.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        warn.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        warn.Children.Add(new FontIcon { Glyph = "\uEA18", FontSize = 18, Foreground = (Brush)res["WarnBrush"], VerticalAlignment = VerticalAlignment.Center });
        var wt = new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(wt, 1); warn.Children.Add(wt);
        warn.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(warn);
        if (extra != null) { if (extra is FrameworkElement fe) fe.HorizontalAlignment = HorizontalAlignment.Center; panel.Children.Add(extra); }

        Button B(string label, string style, bool result)
        {
            var b = new Button { Content = label, Height = 48, CornerRadius = new CornerRadius(24), HorizontalAlignment = HorizontalAlignment.Stretch, Style = (Style)res[style] };
            AutomationProperties.SetName(b, label);
            // HoldAfterAllow is not used while other devices already receive: its Cancel would stop all of them
            b.Click += (_, _) => { if (result && current == RxPage && rxSess.Count == 0) HoldAfterAllow(overlay, panel, who, windows); else RootGrid.Children.Remove(overlay); done.TrySetResult(result); };
            return b;
        }
        var row = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 10, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        var deny = B("Deny", "MiButton", false); var allow = B("Allow", "MiPrimaryButton", true); Grid.SetColumn(allow, 1);
        row.Children.Add(deny); row.Children.Add(allow);
        panel.Children.Add(row);
        overlay.Children.Add(card);
        Grid.SetRowSpan(overlay, 10); Grid.SetColumnSpan(overlay, 10); Canvas.SetZIndex(overlay, 1000);
        RootGrid.Children.Add(overlay);
        return done.Task;
    }
}
