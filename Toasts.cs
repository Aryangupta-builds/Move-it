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
        try { AppNotificationManager.Default.Register(); ok = true; } catch { ok = false; }
    }

    // frac 0..1; valueText is shown on the right of the bar, status under it
    public static void Progress(string title, double frac, string valueText, string status)
    {
        if (!ok) return;
        lock (gate)
        {
            try
            {
                long now = Environment.TickCount64; if (shown && now - lastAt < 1000) return; lastAt = now;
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
            catch { }
        }
    }

    // replaces the progress notification by a plain one (only if a progress notification was shown)
    public static void Done(string title, string text)
    {
        if (!ok) return;
        lock (gate)
        {
            if (!shown) return;
            shown = false;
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
