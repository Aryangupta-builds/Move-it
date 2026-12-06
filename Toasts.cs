using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace MoveIt;

// Real Windows notifications (Action Center) with a PROGRESS BAR while files are received, and a normal "finished" notification at the end.
// Windows App SDK AppNotificationManager. If registering fails on a PC, everything here quietly does nothing (the tray tooltip still works).
public static class Toasts
{
    const string Tag = "moveit-progress", Group = "moveit";
    static bool ok, shown;
    public static bool ShowFile = true, DoneOn = true;   // Settings > Notifications
    static uint seq;
    static long lastAt;
    static readonly object gate = new();

    public static void Init()
    {
        // button clicks of the question notification (Update / Skip / Always update); the handler must be added before Register()
        try { AppNotificationManager.Default.NotificationInvoked += (_, e) => { try { if (e.Arguments.TryGetValue("act", out var act)) { if (act == "stopshare") StopShareRequested?.Invoke(); else Answered?.Invoke(act); } } catch { } }; } catch { }
        try { AppNotificationManager.Default.Register(); ok = true; } catch { ok = false; }
        ShareOff();   // a "Server is open" notification left by a Move It that was killed: nothing is shared now
    }

    /// <summary>The person pressed a button of the question notification: "update", "skip" or "always".</summary>
    public static event Action<string>? Answered;

    /// <summary>The person pressed "Stop sharing" in the notification of an open share link (works while the window is hidden in the tray).</summary>
    public static event Action? StopShareRequested;

    const string ShareTag = "moveit-share";

    // While a share link is open a notification stays in the Action Center (scenario Reminder = it does not disappear by itself) with a Stop sharing button.
    // It is shown even when "transfer finished" notifications are off, because an open server is something the person must always be able to see and stop.
    public static void ShareOn(string text)
    {
        if (!ok) return;
        try
        {
            var n = new AppNotificationBuilder().SetScenario(AppNotificationScenario.Reminder)
                .AddText("Server is open").AddText(text)
                .AddButton(new AppNotificationButton("Stop sharing").AddArgument("act", "stopshare"))
                .BuildNotification();
            n.Tag = ShareTag; n.Group = Group; n.ExpiresOnReboot = true;
            AppNotificationManager.Default.Show(n);
        }
        catch { }
    }

    // removes the "Server is open" notification; tellClosed also shows a plain "Server has been closed" notification (so a hidden window still says it)
    public static void ShareOff(bool tellClosed = false)
    {
        if (!ok) return;
        try { _ = AppNotificationManager.Default.RemoveByTagAsync(ShareTag); } catch { }
        if (!tellClosed) return;
        try { AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText("Server has been closed").AddText("Sharing has stopped. The link no longer works.").BuildNotification()); } catch { }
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
    public static void Notify(string title, string text)
    {
        if (!ok || !DoneOn) return;   // same switch as "transfer finished" (Settings > Notifications)
        try { AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(title).AddText(text).BuildNotification()); } catch { }
    }
}
