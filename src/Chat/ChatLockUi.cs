using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials.UI;

namespace MoveIt;

// Local Chat app lock: Windows Hello (face, fingerprint or PIN) before the chat page is shown. Off by default.
// It asks again after the window was away for more than a minute. It hides the page; the saved messages are sealed separately (ChatVault).
public sealed partial class MainWindow
{
    static string ChatLockFile => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "lock.json");
    ContentControl? chatLockHost;
    FrameworkElement? chatLockPage;
    long chatLeftAt;
    bool chatLockHooked, chatAsking;

    static bool ChatLockOn()
    {
        try { return ChatVault.ReadText(ChatLockFile, "lock", "on", out _) == "1"; }
        catch { return File.Exists(ChatLockFile); }   // unreadable: stay locked
    }

    async Task<bool> ChatVerify()
    {
        if (chatAsking) return false;
        chatAsking = true;
        try
        {
            if (await UserConsentVerifier.CheckAvailabilityAsync() != UserConsentVerifierAvailability.Available)
            {
                await Msg("Windows Hello is needed", "Set up a PIN, fingerprint or face in Windows Settings > Accounts > Sign-in options.");
                return false;
            }
            var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
            return await UserConsentVerifierInterop.RequestVerificationForWindowAsync(window, "Unlock Move It Chat") == UserConsentVerificationResult.Verified;
        }
        catch { return false; }   // never open the chat when the check itself failed
        finally { chatAsking = false; }
    }

    /// the chat page inside a holder that can be covered by the lock
    FrameworkElement ChatLockWrap(FrameworkElement page)
    {
        chatLockPage = page;
        chatLockHost = new ContentControl { Content = page, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        if (!chatLockHooked)
        {
            chatLockHooked = true;
            Activated += (_, e) =>
            {
                if (e.WindowActivationState == WindowActivationState.Deactivated) { if (chatLeftAt == 0 && !chatAsking) chatLeftAt = Environment.TickCount64; return; }
                var away = chatLeftAt != 0 && Environment.TickCount64 - chatLeftAt > 60_000;
                chatLeftAt = 0;
                if (away && ChatLockOn()) ChatCover();
            };
        }
        return chatLockHost;
    }

    void ChatCover()
    {
        if (chatLockHost == null) return;
        var unlock = new Button { Content = "Chat is locked. Unlock", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        unlock.Click += async (_, _) => { if (await ChatVerify() && chatLockHost != null) chatLockHost.Content = chatLockPage; };
        chatLockHost.Content = unlock;
    }

    void AddChatLockSwitch(Panel root, Action render)
    {
        var on = ChatLockOn();
        var b = new Button { Content = on ? "App lock: on (turn off)" : "App lock: off (turn on)", Style = ChatRes("MiButton"), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += async (_, _) =>
        {
            if (!await ChatVerify()) return;
            try { ChatVault.WriteText(ChatLockFile, "lock", "on", on ? "0" : "1"); } catch (Exception ex) { await Msg("Not saved", Plain.Why(ex)); }
            render();
        };
        root.Children.Add(b);
    }
}
