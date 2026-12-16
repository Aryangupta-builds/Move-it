using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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

    // laptop to laptop: the sender passed the pairing code, now the person here decides (Allow / Deny). Asked once per sender while receiving.
    Task<bool> AskReceiveAsync(string who, int count, long total)
    {
        var tcs = new TaskCompletionSource<bool>();
        RxSessionAsk(tcs.Task);   // the Receive radar's record: awaiting approval, then the answer
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (IsTrustedSender(who)) { tcs.TrySetResult(true); return; }   // allowed before with "Don't ask again" (Settings > Transfers can forget it)
            if (pairDialogOpen || dialogOpen) { tcs.TrySetResult(false); return; }
            pairDialogOpen = true;
            try
            {
                var remember = new CheckBox { Content = $"Don't ask again for {who}", Margin = new Thickness(0, 12, 0, 0) };
                var body = new StackPanel();
                body.Children.Add(new TextBlock
                {
                    Text = $"{who} wants to send {count} file(s), {Fmt(total)}, to this laptop. Only allow it if it is your laptop. " +
                           "You will not be asked again for this laptop until you stop receiving.",
                    TextWrapping = TextWrapping.Wrap
                });
                body.Children.Add(remember);
                var d = new ContentDialog
                {
                    XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme, Title = "Receive files?",
                    Content = body,
                    PrimaryButtonText = "Allow", CloseButtonText = "Deny", DefaultButton = ContentDialogButton.Close, PrimaryButtonStyle = (Style)Application.Current.Resources["MiPrimaryButton"], CloseButtonStyle = (Style)Application.Current.Resources["MiButton"], CornerRadius = new CornerRadius(14)
                };
                d.Opened += (_, _) => d.Focus(FocusState.Programmatic);   // focus leaves the text box behind, so no on-screen keyboard pops up
                var r = await d.ShowAsync();
                if (r == ContentDialogResult.Primary && remember.IsChecked == true) TrustSender(who);
                tcs.TrySetResult(r == ContentDialogResult.Primary);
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
            if (pairDialogOpen) { tcs.TrySetResult(false); return; }
            pairDialogOpen = true;
            try
            {
                var d = new ContentDialog
                {
                    XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme, Title = "Connect a phone?",
                    Content = new TextBlock { Text = who + " wants to connect to this laptop. Only allow it if it is your phone or tablet.", TextWrapping = TextWrapping.Wrap },
                    PrimaryButtonText = "Allow", CloseButtonText = "Deny", DefaultButton = ContentDialogButton.Close, PrimaryButtonStyle = (Style)Application.Current.Resources["MiPrimaryButton"], CloseButtonStyle = (Style)Application.Current.Resources["MiButton"], CornerRadius = new CornerRadius(14)
                };
                d.Opened += (_, _) => d.Focus(FocusState.Programmatic);   // focus leaves the text box behind, so no on-screen keyboard pops up
                var r = await d.ShowAsync();
                tcs.TrySetResult(r == ContentDialogResult.Primary);
            }
            catch { tcs.TrySetResult(false); }
            finally { pairDialogOpen = false; }
        });
        return tcs.Task;
    }
}
