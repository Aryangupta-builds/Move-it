using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// RECEIVE > "Website" (3.4). No Wireless/Cable question: it goes straight to wireless and shows the QR code at once.
// Switch: "Same Wi-Fi (fastest)" or "From anywhere" (a QuickTunnel to the WebShare port, long random code instead of 6 digits, no /pair prompt).
// From anywhere, every incoming batch needs an Accept on this laptop (WebShare.ApproveUpload).
// Written, NOT compiled, NOT tested over a real tunnel.
public sealed partial class MainWindow
{
    bool rxAnywhere, rxWhereLoading; QuickTunnel? rxTunnel;

    void RxFromWeb_Click(object s, RoutedEventArgs e)
    {
        rxAnywhere = false;
        ApplyLink(LinkUse.ReceivePhone, null);   // wireless only, no question
        StartReceiving(true);
    }

    void RxWhere_Changed(object s, SelectionChangedEventArgs e)
    {
        if (rxWhereLoading) return;
        bool any = RxWhere.SelectedIndex == 1;
        if (any == rxAnywhere) return;
        rxAnywhere = any;
        StartReceiving(true);   // a new session with a new code: the old QR / link stops working
    }

    // called by StartReceiving(true) after web.Start()
    void StartWebQr(string code)
    {
        rxWhereLoading = true; RxWhere.SelectedIndex = rxAnywhere ? 1 : 0; RxWhere.Visibility = Visibility.Visible; rxWhereLoading = false;
        if (!rxAnywhere) { ShowQr($"http://{Net.LocalIp()}:{WebShare.Port}/?c={code}"); return; }
        if (!QuickTunnel.Available) { rxAnywhere = false; DispatcherQueue.TryEnqueue(() => { StartReceiving(true); RxStatus.Text = "The internet tunnel program is not inside this copy of Move It. I switched back to Same Wi-Fi."; }); return; }
        RxStatus.Text = "Opening a secure link…";
        var t = new QuickTunnel(); rxTunnel = t; int gen = rxGen;
        t.Ready = url => DispatcherQueue.TryEnqueue(() => { if (gen != rxGen || rxTunnel != t) return; ShowQr(url + "/?c=" + code, null); RxStatus.Text = "Anyone with this link can ask to send files. I ask you before anything is saved."; });
        t.Failed = msg => DispatcherQueue.TryEnqueue(() => { if (gen != rxGen || rxTunnel != t) return; rxAnywhere = false; StartReceiving(true); RxStatus.Text = msg + " I switched back to Same Wi-Fi."; });
        t.Start(WebShare.Port);
    }

    // PC -> browser: pick files the connected browser may download (same network only)
    async void RxOffer_Click(object s, RoutedEventArgs e)
    {
        var target = web;
        if (target == null || rxAnywhere) { await Msg("Offer files", "This works on the same Wi-Fi only. Choose the same-network option first."); return; }
        var p = Init(new Windows.Storage.Pickers.FileOpenPicker()); p.FileTypeFilter.Add("*");
        var files = await p.PickMultipleFilesAsync();
        if (files.Count == 0 || web != target) return;
        target.Offer(files.Select(f => f.Path));
        RxStatus.Text = files.Count + " file(s) are now listed on the connected browser's page.";
    }

    async void RxDiag_Click(object s, RoutedEventArgs e)
    {
        RxDiagBtn.IsEnabled = false;
        try { var text = await NetDiag.RunAsync(WebShare.Port, rxAnywhere, LinkShare.NormalizeWorker(LinkShare.DefaultWorker)); await Msg("Why is it not working?", text); }
        catch (Exception ex) { await Msg("Why is it not working?", "The check itself failed: " + ex.Message); }
        finally { RxDiagBtn.IsEnabled = true; }
    }

    void StopRxTunnel() { var t = rxTunnel; rxTunnel = null; try { t?.Dispose(); } catch { } }

    // an upload batch arrived through the tunnel: show who, how many files, the first name and the total size; nothing is saved before Accept
    Task<bool> AskWebUploadAsync(string who, int count, long total, string firstName)
    {
        // same Wi-Fi: a sender that was allowed with "Don't ask again" goes straight through
        if (!rxAnywhere && IsTrustedSender(who)) return Task.FromResult(true);
        var tcs = new TaskCompletionSource<bool>();
        DispatcherQueue.TryEnqueue(async () =>
        {
            // another popup is open: wait for it instead of silently refusing the sender
            for (int i = 0; i < 60 && (pairDialogOpen || dialogOpen); i++) await Task.Delay(500);
            if (pairDialogOpen || dialogOpen) { tcs.TrySetResult(false); return; }
            pairDialogOpen = true;
            try
            {
                string name = string.IsNullOrEmpty(firstName) ? "" : Uri.UnescapeDataString(firstName);
                string from = rxAnywhere ? $"Someone on the internet ({who})" : who;
                var panel = new StackPanel { Spacing = 8 };
                panel.Children.Add(new TextBlock { Text = $"{from} wants to send {(count > 0 ? count + " file(s)" : "files")}, {Fmt(total)}, to this laptop.", TextWrapping = TextWrapping.Wrap });
                if (name != "") panel.Children.Add(new TextBlock { Text = "First file: " + name, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
                panel.Children.Add(new TextBlock { Text = "Nothing is saved until you accept. Only accept it if you expect it.", TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
                var d = new ContentDialog
                {
                    XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme, Title = "Accept these files?", Content = panel,
                    PrimaryButtonText = "Accept", CloseButtonText = "Decline", DefaultButton = ContentDialogButton.Primary,
                    PrimaryButtonStyle = (Style)Application.Current.Resources["MiPrimaryButton"], CloseButtonStyle = (Style)Application.Current.Resources["MiButton"], CornerRadius = new CornerRadius(14)
                };
                d.Opened += (_, _) => d.Focus(FocusState.Programmatic);
                tcs.TrySetResult(await d.ShowAsync() == ContentDialogResult.Primary);
            }
            catch { tcs.TrySetResult(false); }
            finally { pairDialogOpen = false; }
        });
        return tcs.Task;
    }
}
