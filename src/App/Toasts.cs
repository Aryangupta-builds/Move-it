using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace MoveIt;

// Real Windows notifications (Action Center) with a PROGRESS BAR while files are received, and a normal "finished" notification at the end.
// Windows App SDK AppNotificationManager. If registering fails on a PC, everything here quietly does nothing (the tray tooltip still works).
public static class Toasts
{
    const string Tag = "moveit-progress", Group = "moveit";
    static bool ok, shown, shareUp;   // shareUp: the "Server is open" notification was posted by this process and not removed yet
    public static bool ShowFile = true, DoneOn = true;   // Settings > Notifications
    static uint seq;
    static long lastAt;
    static readonly object gate = new();

    public static void Init()
    {
        // button clicks of the question notification (Update / Skip / Always update); the handler must be added before Register()
        try { AppNotificationManager.Default.NotificationInvoked += (_, e) => { try { if (e.Arguments.TryGetValue("act", out var act)) { if (act == "stopshare") StopShareRequested?.Invoke(); else if (act == "stopchat") StopChatRequested?.Invoke(); else if (act == "morechat") MoreChatRequested?.Invoke(); else if (act == "copyclip") { if (e.Arguments.TryGetValue("id", out var cid)) CopyClipRequested?.Invoke(cid); } else if (act == "cancelfiles") { if (e.Arguments.TryGetValue("peer", out var p)) CancelFilesRequested?.Invoke(p); } else Answered?.Invoke(act); } } catch { } }; } catch { }
        try { AppNotificationManager.Default.Register(); ok = true; } catch { ok = false; }
        shareUp = true; ShareOff();   // a "Server is open" notification left by a Move It that was killed: nothing is shared now (forced once, even though this process posted none)
        chatUp = true; ChatOff();     // the same for "Chat is receiving in the background"
        // safety net: if the process ends in a way that skips the normal close path (Environment.Exit, crash handler), the notification is still removed
        try { AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { ShareOff(); ChatOff(); foreach (var t in fileTags.ToList()) RemoveFileToast(t); } catch { } }; } catch { }
    }

    /// <summary>The person pressed a button of the question notification: "update", "skip" or "always".</summary>
    public static event Action<string>? Answered;

    /// <summary>The person pressed "Stop sharing" in the notification of an open share link (works while the window is hidden in the tray).</summary>
    public static event Action? StopShareRequested;

    const string ShareTag = "moveit-share", ClosedTag = "moveit-share-closed";

    /// <summary>The person pressed "Stop receiving" in the notification of chat background receiving.</summary>
    public static event Action? StopChatRequested;
    const string ChatTag = "moveit-chat-bg";
    static bool chatUp;

    // While Local Chat receives with its page closed, a notification stays in the Action Center with a Stop button (like an open share link): it is always visible and stoppable.
    public static void ChatOn(string text)
    {
        if (!ok) return;
        try
        {
            var n = new AppNotificationBuilder().SetScenario(AppNotificationScenario.Reminder)
                .AddText("Chat is receiving in the background").AddText(Clip(text, 60))
                .AddButton(new AppNotificationButton("Stop receiving").AddArgument("act", "stopchat"))
                .BuildNotification();
            n.Tag = ChatTag; n.Group = Group; n.ExpiresOnReboot = true;
            AppNotificationManager.Default.Show(n);
            chatUp = true;
        }
        catch { }
    }

    public static void ChatOff()
    {
        if (!ok) return;
        if (chatUp) { chatUp = false; RemoveNow(ChatTag); }
    }

    // a new chat message: who it is from, never what it says
    public static void ChatMessage(string name)
    {
        if (!ok) return;
        try
        {
            var n = new AppNotificationBuilder().AddText("New chat message").AddText("From " + Clip(name, 40)).BuildNotification();
            n.Tag = "moveit-chat-msg"; n.Group = Group; n.ExpiresOnReboot = true; n.Expiration = DateTimeOffset.Now.AddHours(1);
            AppNotificationManager.Default.Show(n);
        }
        catch { }
    }

    public static event Action? MoreChatRequested;
    public static event Action<string>? CancelFilesRequested;

    static uint fileSeq;
    static readonly HashSet<string> fileTags = new();
    static string FileTag(string peer) => "xf-" + (peer.Length > 50 ? peer.Substring(0, 50) : peer);

    public static void FileProgress(string peer, string name, double part, bool first)
    {
        if (!ok) return;
        try
        {
            var data = new AppNotificationProgressData(++fileSeq) { Value = Math.Clamp(part, 0, 1), Status = "Transferring" };
            if (!first) { _ = AppNotificationManager.Default.UpdateAsync(data, FileTag(peer), Group); return; }
            var n = new AppNotificationBuilder().AddText(Clip("Files with " + name, 60))
                .AddProgressBar(new AppNotificationProgressBar().BindValue().BindStatus())
                .AddButton(new AppNotificationButton("Cancel files").AddArgument("act", "cancelfiles").AddArgument("peer", peer))
                .BuildNotification();
            n.Tag = FileTag(peer); n.Group = Group; n.ExpiresOnReboot = true; n.Progress = data;
            AppNotificationManager.Default.Show(n);
            fileTags.Add(n.Tag);
        }
        catch { }
    }

    public static void FileProgressOff(string peer) => RemoveFileToast(FileTag(peer));
    static void RemoveFileToast(string tag)
    {
        if (!ok) return;
        try { _ = AppNotificationManager.Default.RemoveByTagAndGroupAsync(tag, Group); fileTags.Remove(tag); } catch { }
    }

    public static void ChatEnding()
    {
        if (!ok) return;
        try
        {
            var n = new AppNotificationBuilder().AddText("Chat stops receiving soon").AddText("Background receiving ends in about 5 minutes.")
                .AddButton(new AppNotificationButton("Keep 1 more hour").AddArgument("act", "morechat")).BuildNotification();
            n.Tag = "moveit-chat-info"; n.Group = Group; n.ExpiresOnReboot = true; n.Expiration = DateTimeOffset.Now.AddMinutes(5);
            AppNotificationManager.Default.Show(n);
        }
        catch { }
    }

    public static void ChatInfo(string title, string text)
    {
        if (!ok) return;
        try
        {
            var n = new AppNotificationBuilder().AddText(Clip(title, 40)).AddText(Clip(text, 80)).BuildNotification();
            n.Tag = "moveit-chat-info"; n.Group = Group; n.ExpiresOnReboot = true; n.Expiration = DateTimeOffset.Now.AddMinutes(30);
            AppNotificationManager.Default.Show(n);
        }
        catch { }
    }

    // While a share link is open a notification stays in the Action Center (scenario Reminder = it does not disappear by itself) with a Stop sharing button.
    // It is shown even when "transfer finished" notifications are off, because an open server is something the person must always be able to see and stop.
    public static void ShareOn(string text)
    {
        if (!ok) return;
        RemoveNow(ClosedTag);   // an old "Server has been closed" notice is no longer true
        try
        {
            var n = new AppNotificationBuilder().SetScenario(AppNotificationScenario.Reminder)
                .AddText("Server is open").AddText(text)
                .AddButton(new AppNotificationButton("Stop sharing").AddArgument("act", "stopshare"))
                .BuildNotification();
            n.Tag = ShareTag; n.Group = Group; n.ExpiresOnReboot = true;
            AppNotificationManager.Default.Show(n);
            shareUp = true;
        }
        catch { }
    }

    // removes the "Server is open" notification; tellClosed also shows a plain "Server has been closed" notification (so a hidden window still says it)
    public static void ShareOff(bool tellClosed = false)
    {
        if (!ok) return;
        if (shareUp) { shareUp = false; RemoveNow(ShareTag); }   // same tag + group as ShareOn; skipped when nothing is up (ShareClose calls this twice)
        if (!tellClosed) return;
        try
        {
            var n = new AppNotificationBuilder().AddText("Server has been closed").AddText("Sharing has stopped. The link no longer works.").BuildNotification();
            n.Tag = ClosedTag; n.Group = Group; n.ExpiresOnReboot = true; n.Expiration = DateTimeOffset.Now.AddMinutes(1);   // short notice, leaves the Action Center by itself
            AppNotificationManager.Default.Show(n);
        }
        catch { }
    }

    // Removes by the SAME tag and group the notification was posted with. It waits (at most 1.5 s) so that the removal is finished before
    // the app exits, and so that it cannot remove a notification that is shown right after it.
    static void RemoveNow(string tag)
    {
        try { Task.Run(async () => await AppNotificationManager.Default.RemoveByTagAndGroupAsync(tag, Group)).Wait(1500); } catch { }
    }

    // a notification with three buttons: Update, Skip, Always update (used when an app has a new version)
    public static void Ask(string title, string text)
    {
        if (!ok) return;
        try
        {
            var n = new AppNotificationBuilder().AddText(title).AddText(text)
                .AddButton(new AppNotificationButton("Update").AddArgument("act", "update"))
                .AddButton(new AppNotificationButton("Skip").AddArgument("act", "skip"))
                .AddButton(new AppNotificationButton("Always update").AddArgument("act", "always"))
                .BuildNotification();
            AppNotificationManager.Default.Show(n);
        }
        catch { }
    }

    // The newest update that was held back by the 1-second limit. It is sent by a timer a moment later, so the notification never stays on an old text
    // (before, a "Downloading 0%" that came 300 ms after "Starting..." was dropped and the notification said "Starting..." for minutes).
    static (string Title, double Frac, string Value, string Status)? pending;
    static System.Threading.Timer? flushTimer;

    // Windows shows one line for the title and one for the status and cuts the rest. Keep both short so no word is cut in the middle.
    static string Clip(string t, int max)
    {
        t = (t ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (t.Length <= max) return t;
        int cut = t.LastIndexOf(' ', max - 1);
        return t.Substring(0, cut > max / 2 ? cut : max - 1).TrimEnd(' ', '.', ',', ':', ';') + "\u2026";
    }

    // frac 0..1; valueText is shown on the right of the bar, status under it
    public static void Progress(string title, double frac, string valueText, string status)
    {
        if (!ok) return;
        title = Clip(title, 40); status = Clip(status, 42);
        lock (gate)
        {
            try
            {
                long now = Environment.TickCount64;
                if (shown && now - lastAt < 1000)
                {
                    pending = (title, frac, valueText, status);
                    flushTimer ??= new System.Threading.Timer(_ => FlushPending(), null, (int)Math.Max(50, 1050 - (now - lastAt)), System.Threading.Timeout.Infinite);
                    return;
                }
                SendProgress(title, frac, valueText, status);
            }
            catch { }
        }
    }

    // caller holds the lock
    static void SendProgress(string title, double frac, string valueText, string status)
    {
        lastAt = Environment.TickCount64;
        frac = Math.Clamp(frac, 0, 1);
        if (!shown)
        {
            var n = new AppNotificationBuilder()
                .AddText(title)
                .AddProgressBar(new AppNotificationProgressBar().BindTitle().BindValue().BindValueStringOverride().BindStatus())
                .BuildNotification();
            n.Tag = Tag; n.Group = Group;
            n.Progress = new AppNotificationProgressData(++seq) { Title = title, Value = frac, ValueStringOverride = valueText, Status = status };
            AppNotificationManager.Default.Show(n);
            shown = true;
        }
        else
        {
            var d = new AppNotificationProgressData(++seq) { Title = title, Value = frac, ValueStringOverride = valueText, Status = status };
            _ = AppNotificationManager.Default.UpdateAsync(d, Tag, Group);
        }
    }

    static void FlushPending()
    {
        lock (gate)
        {
            try { flushTimer?.Dispose(); } catch { }
            flushTimer = null;
            var p = pending; pending = null;
            if (p == null || !shown) return;
            try { SendProgress(p.Value.Title, p.Value.Frac, p.Value.Value, p.Value.Status); } catch { }
        }
    }

    static void DropPending()
    {
        pending = null;
        try { flushTimer?.Dispose(); } catch { }
        flushTimer = null;
    }

    // replaces the progress notification by a plain one (only if a progress notification was shown)
    public static void Done(string title, string text)
    {
        if (!ok) return;
        lock (gate)
        {
            if (!shown) return;
            shown = false; DropPending();
            if (!DoneOn) { try { _ = AppNotificationManager.Default.RemoveByTagAsync(Tag); } catch { } return; }
            try
            {
                _ = AppNotificationManager.Default.RemoveByTagAsync(Tag);
                AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(title).AddText(text).BuildNotification());
            }
            catch { }
        }
    }

    // a plain notification that does not need a progress notification before it (used by the automatic updates)
    /// <summary>The person pressed "Copy" in the notification of a clipboard item from a paired device.</summary>
    public static event Action<string>? CopyClipRequested;

    /// <summary>can Windows notifications be shown at all (false: the caller asks in a dialog instead)</summary>
    public static bool Ready => ok;

    // a clipboard item arrived: what kind and from whom, never the content (it could be a password). Nothing is copied until the person presses Copy.
    public static void ClipArrived(string from, string what, string id)
    {
        if (!ok) return;
        try
        {
            var n = new AppNotificationBuilder().AddText("Clipboard from " + Clip(from, 40)).AddText(what)
                .AddButton(new AppNotificationButton("Copy").AddArgument("act", "copyclip").AddArgument("id", id))
                .BuildNotification();
            n.Tag = "moveit-clip-" + id; n.Group = Group; n.ExpiresOnReboot = true; n.Expiration = DateTimeOffset.Now.AddMinutes(10);
            AppNotificationManager.Default.Show(n);
        }
        catch { }
    }

    // feedback for something the person did on purpose (sending the clipboard) or turned on (auto copy): not tied to the "transfer finished" switch
    public static void ClipNote(string title, string text)
    {
        if (!ok) return;
        try { AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(title).AddText(text).BuildNotification()); } catch { }
    }

    public static void Notify(string title, string text)
    {
        if (!ok || !DoneOn) return;   // same switch as "transfer finished" (Settings > Notifications)
        try { AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(title).AddText(text).BuildNotification()); } catch { }
    }
}
