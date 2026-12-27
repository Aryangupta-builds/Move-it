using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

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
                bool ok = await DevicePrompt(true, "Receive files?", $"{who} wants to send {count} file(s), {Fmt(total)}, to this laptop. Only allow it if it is your laptop.", remember);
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
                tcs.TrySetResult(await DevicePrompt(false, "Connect this device?", who + " wants to connect to this laptop. Only allow it if it is your phone or tablet.", null));
            }
            catch { tcs.TrySetResult(false); }
            finally { pairDialogOpen = false; }
        });
        return tcs.Task;
    }

    Grid? allowWait;
    CancellationTokenSource? allowWaitCts;

    // After Allow the popup stays as a plain waiting screen until the transfer view is ready, so the QR page never shows through
    void HoldAfterAllow(Grid overlay, StackPanel panel)
    {
        CloseAllowWait();
        allowWait = overlay;
        panel.Children.Clear();
        panel.Children.Add(new ProgressRing { IsActive = true, Width = 56, Height = 56, HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = "Allowed. Starting the transfer…", FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center });
        var cancel = new Button { Content = "Cancel", Width = 160, Height = 44, HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["MiButton"] };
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

    // Full-window popup on the theme background (pure black with OLED on), with the sender's platform logo
    Task<bool> DevicePrompt(bool? windows, string title, string text, UIElement? extra)
    {
        var done = new TaskCompletionSource<bool>();
        // Android: the same logo picture the rest of the app uses (round antennas, clean dome). Windows: four squares.
        FrameworkElement logo = windows == true
            ? new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry), "M0,0 H11 V11 H0 Z M13,0 H24 V11 H13 Z M0,13 H11 V24 H0 Z M13,13 H24 V24 H13 Z"),
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 120, 212)),
                Stretch = Stretch.Uniform, Width = 88, Height = 88
            }
            : new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/android-logo.png")), Stretch = Stretch.Uniform, Width = 112, Height = 112 };
        logo.HorizontalAlignment = HorizontalAlignment.Center;
        var panel = new StackPanel { Spacing = 16, MaxWidth = 420, Padding = new Thickness(24), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        // Looks like the home screen (same background colour, pure black with OLED on) but fully solid: the page behind never shows through.
        var solid = RootGrid.Background is SolidColorBrush sb ? Windows.UI.Color.FromArgb(255, sb.Color.R, sb.Color.G, sb.Color.B) : Windows.UI.Color.FromArgb(255, 16, 17, 20);
        var overlay = new Grid { Background = new SolidColorBrush(solid) };
        Button B(string label, string style, bool result)
        {
            var b = new Button { Content = label, Width = 160, Height = 44, CornerRadius = new CornerRadius(22), Style = (Style)Application.Current.Resources[style] };
            b.CornerRadius = new CornerRadius(22);
            // HoldAfterAllow is not used while other devices already receive: its Cancel would stop all of them
            b.Click += (_, _) => { if (result && current == RxPage && rxSess.Count == 0) HoldAfterAllow(overlay, panel); else RootGrid.Children.Remove(overlay); done.TrySetResult(result); };
            return b;
        }
        if (windows != null) panel.Children.Add(logo);   // no logo for iPhone, Mac and unknown senders
        panel.Children.Add(new TextBlock { Text = title, FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        if (extra != null) panel.Children.Add(extra);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(B("Deny", "MiButton", false));
        row.Children.Add(B("Allow", "MiPrimaryButton", true));
        panel.Children.Add(row);
        overlay.Children.Add(panel);
        Grid.SetRowSpan(overlay, 10); Grid.SetColumnSpan(overlay, 10); Canvas.SetZIndex(overlay, 1000);
        RootGrid.Children.Add(overlay);
        return done.Task;
    }
}
