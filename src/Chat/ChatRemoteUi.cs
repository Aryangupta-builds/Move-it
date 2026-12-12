using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Local Chat, optional remote connection (Phase 9B, hardened in 9B+): the dialog to turn it on (for a time you pick) or off, to allow files over remote, and to allow one device. See ChatRemote.cs.
public sealed partial class MainWindow
{
    async Task ChatRemoteDialog(ChatDevice d)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        try
        {
            var on = ChatRemote.Enabled;
            var allowed = on ? ChatRemote.Endpoint(d.Id) : null;
            var text = on
                ? "Remote access is ON (" + ChatRemote.RemainingText() + "; then it switches itself off). A device you allow can reach this laptop from outside your home or office network. Everything stays end-to-end encrypted, and only paired devices are accepted."
                : "Remote access is OFF. Chat only works inside your local network, and nothing is sent to the internet.";
            if (on) text += allowed == null ? "\n\nThis device is not allowed remotely." : allowed.Length == 0 ? "\n\nThis device may connect to this laptop remotely. No address is saved for it." : "\n\nThis device is allowed remotely. Saved address: " + allowed;
            text += "\n\nMove It uses no server of its own: to be reachable from outside, the other device needs an address you type (a router port-forward to port " + ChatRemote.DefaultPort + ", or a VPN address). Turning remote access off closes remote chats and forgets all remote addresses.";
            Action? onUpnp = null;
            var body0 = new StackPanel { Spacing = 10 };
            body0.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            if (on)
            {
                var files = new CheckBox { Content = "Allow files over remote access (slow, and uses internet data)", IsChecked = ChatRemote.FilesAllowed };
                files.Checked += (_, _) => { try { ChatRemote.SetFiles(true); } catch { } };
                files.Unchecked += (_, _) => { try { ChatRemote.SetFiles(false); } catch { } };
                body0.Children.Add(files);
                // automatic router port (Phase 9D): the router is asked to forward the chat port while remote access is on
                var upnp = new CheckBox { Content = "Open the router port automatically (UPnP)", IsChecked = ChatRemote.Upnp };
                upnp.Checked += (_, _) => { try { ChatRemote.SetUpnp(true); } catch { } };
                upnp.Unchecked += (_, _) => { try { ChatRemote.SetUpnp(false); } catch { } };
                body0.Children.Add(upnp);
                var upnpStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = ChatUpnp.Status.Length > 0 ? ChatUpnp.Status : "Asks your router to forward port " + ChatEngine.Port + " to this laptop only while remote access is on (a short lease, renewed, removed when it ends). Many routers have UPnP off, and some providers share one address between customers: then it cannot work. Off by default." };
                onUpnp = () => DispatcherQueue.TryEnqueue(() => { if (ChatUpnp.Status.Length > 0) upnpStatus.Text = ChatUpnp.Status; });
                ChatUpnp.StatusChanged += onUpnp;
                body0.Children.Add(upnpStatus);
                // relay (Phase 9C): a server you run yourself, for devices that cannot reach each other directly
                body0.Children.Add(new TextBlock { Text = "Relay server (optional): for devices that cannot connect directly. You run it yourself (tools/relay). It only passes encrypted data and cannot read anything. Both devices need the same address.", TextWrapping = TextWrapping.Wrap });
                var relayBox = new TextBox { Text = ChatRemote.Relay, MaxLength = 253, PlaceholderText = "relay.example.com:" + ChatRemote.DefaultRelayPort + " (empty = no relay)" };
                var relayResult = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var relaySave = new Button { Content = "Save relay" };
                relaySave.Click += (_, _) => { try { ChatRemote.SetRelay(relayBox.Text); relayResult.Text = relayBox.Text.Trim().Length == 0 ? "Relay removed." : "Saved. Allowed devices now wait for calls on the relay."; } catch (Exception ex) { relayResult.Text = ex.Message; } };
                var relayTest = new Button { Content = "Test relay" };
                relayTest.Click += async (_, _) =>
                {
                    relayTest.IsEnabled = false; relayResult.Text = "Testing...";
                    try { relayResult.Text = await ChatEngine.TestRelay(relayBox.Text); } catch { relayResult.Text = "The test could not run."; }
                    finally { relayTest.IsEnabled = true; }
                };
                var relayRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                relayRow.Children.Add(relaySave); relayRow.Children.Add(relayTest);
                body0.Children.Add(relayBox); body0.Children.Add(relayRow); body0.Children.Add(relayResult);
            }
            var dlg = new ContentDialog
            { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14), 
                Title = "Remote access", Content = body0,
                PrimaryButtonText = on ? "Turn off (revoke)" : "Turn on...", SecondaryButtonText = on ? "This device..." : "", CloseButtonText = "Close",
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            };
            var r = await dlg.ShowAsync();
            if (onUpnp != null) ChatUpnp.StatusChanged -= onUpnp;
            if (r == ContentDialogResult.Primary)
            {
                if (on) { ChatRemote.SetEnabled(false); return; }
                var pick = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var (label, _) in ChatRemote.Durations) pick.Items.Add(label);
                pick.SelectedIndex = Array.FindIndex(ChatRemote.Durations, x => x.Minutes == ChatRemote.DefaultMinutes);
                var warn = new StackPanel { Spacing = 8 };
                warn.Children.Add(new TextBlock { Text = "For how long? Remote access switches itself off after this time, so an open router port does not stay open by accident. You can turn it off earlier, and on again later.", TextWrapping = TextWrapping.Wrap });
                warn.Children.Add(pick);
                warn.Children.Add(new TextBlock { Text = "Opening port " + ChatRemote.DefaultPort + " on your router makes it visible on the internet. Only paired and allowed devices get any answer, but open it only when you need it and close it again afterwards. Files over remote stay off until you allow them.", TextWrapping = TextWrapping.Wrap });
                var r1 = await new ContentDialog
                { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14), 
                    Title = "Turn on remote access", Content = warn, PrimaryButtonText = "Turn on", CloseButtonText = "Cancel",
                    XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
                }.ShowAsync();
                if (r1 == ContentDialogResult.Primary) ChatRemote.SetEnabled(true, ChatRemote.Durations[Math.Max(0, pick.SelectedIndex)].Minutes);
                return;
            }
            if (r != ContentDialogResult.Secondary || !on) return;
            var tb = new TextBox { Text = allowed ?? "", MaxLength = 253, PlaceholderText = "name.example.com:50621 (empty = no address)" };
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock { Text = "Address to reach this device from outside. Leave it empty to only let it connect to this laptop.", TextWrapping = TextWrapping.Wrap });
            body.Children.Add(tb);
            var result = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var test = new Button { Content = "Test address" };
            test.Click += async (_, _) =>
            {
                test.IsEnabled = false; result.Text = "Testing...";
                try { result.Text = await ChatRemote.Test(tb.Text); } catch { result.Text = "The test could not run."; }
                finally { test.IsEnabled = true; }
            };
            body.Children.Add(test); body.Children.Add(result);
            var r2 = await new ContentDialog
            { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14), 
                Title = "Allow this device remotely", Content = body, PrimaryButtonText = "Save", SecondaryButtonText = allowed != null ? "Stop allowing" : "", CloseButtonText = "Cancel",
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
            if (r2 == ContentDialogResult.Primary)
            {
                try { ChatRemote.Allow(d.Id, tb.Text); }
                catch (Exception ex) { dialogOpen = false; await Msg("Not saved", ex.Message); dialogOpen = true; }
            }
            else if (r2 == ContentDialogResult.Secondary) ChatRemote.Stop(d.Id);
        }
        finally { dialogOpen = false; }
    }
}
