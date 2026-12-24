using Microsoft.Win32;
namespace MoveIt;

// Windows startup entry. One fixed value name ("MoveIt") under HKCU\...\Run, so it can never be duplicated.
// Task Manager / Settings > Apps > Startup show it and write their own on/off flag to StartupApproved\Run.
// Phase 14: what Windows says about "start with Windows", so a refusal is explained instead of one generic sentence.
public enum StartupState { Off, On, OnByPolicy, BlockedByUser, BlockedByPolicy, Unknown }

public static class StartupReg
{
    /// plain words for the person (what is set and what to do), never a code
    public static string Explain(StartupState st) => st switch
    {
        StartupState.On => "Move It starts when you sign in to Windows.",
        StartupState.Off => "Move It does not start when you sign in to Windows.",
        StartupState.OnByPolicy => "Your organization makes Move It start with Windows, so it cannot be switched off here.",
        StartupState.BlockedByUser => "Windows has Move It switched off for startup (in Settings or Task Manager). Only Windows can turn it back on: open Settings > Apps > Startup and switch Move It on.",
        StartupState.BlockedByPolicy => "Your organization does not allow Move It to start with Windows, so it cannot be turned on here.",
        _ => "Windows did not say whether Move It starts with Windows. Check Settings > Apps > Startup.",
    };

#if STORE_BUILD
    // Store edition: a manifest StartupTask (TaskId must equal the one in Package.appxmanifest). No registry write at all.
    const string TaskId = "MoveItStartup";
    static T Wait<T>(Func<Task<T>> f) => Task.Run(f).GetAwaiter().GetResult();   // off the UI thread, so waiting cannot deadlock it

    public static StartupState State()
    {
        try
        {
            return Wait(async () =>
            {
                var t = await Windows.ApplicationModel.StartupTask.GetAsync(TaskId);
                return t.State switch
                {
                    Windows.ApplicationModel.StartupTaskState.Enabled => StartupState.On,
                    Windows.ApplicationModel.StartupTaskState.EnabledByPolicy => StartupState.OnByPolicy,
                    Windows.ApplicationModel.StartupTaskState.DisabledByUser => StartupState.BlockedByUser,
                    Windows.ApplicationModel.StartupTaskState.DisabledByPolicy => StartupState.BlockedByPolicy,
                    Windows.ApplicationModel.StartupTaskState.Disabled => StartupState.Off,
                    _ => StartupState.Unknown,
                };
            });
        }
        catch { return StartupState.Unknown; }
    }

    public static bool IsEnabled()
    {
        try { return Wait(async () => { var t = await Windows.ApplicationModel.StartupTask.GetAsync(TaskId); return t.State == Windows.ApplicationModel.StartupTaskState.Enabled || t.State == Windows.ApplicationModel.StartupTaskState.EnabledByPolicy; }); }
        catch { return false; }
    }

    public static bool Set(bool on)
    {
        try
        {
            Wait(async () =>
            {
                var t = await Windows.ApplicationModel.StartupTask.GetAsync(TaskId);
                if (on) await t.RequestEnableAsync(); else t.Disable();
                return true;
            });
            return IsEnabled() == on;
        }
        catch { return false; }
    }
#else
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string Name = "MoveIt";

    static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MoveIt.exe");

    // True only if the entry exists AND the user has not switched it off in Task Manager / Windows Settings.
    public static bool IsEnabled()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(Name) is not string) return false;
            using var ap = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            if (ap?.GetValue(Name) is byte[] b && b.Length > 0 && (b[0] & 1) == 1) return false;   // 03 = disabled by user
            return true;
        }
        catch { return false; }
    }

    public static StartupState State()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(Name) is not string) return StartupState.Off;
            return IsEnabled() ? StartupState.On : StartupState.BlockedByUser;   // the entry exists but the person switched it off in Task Manager / Settings
        }
        catch { return StartupState.Unknown; }
    }

    // Turning it on in MoveIt is explicit consent, so a flag set earlier in Task Manager is cleared.
    public static bool Set(bool on)
    {
        try
        {
            if (on)
            {
                using var run = Registry.CurrentUser.CreateSubKey(RunKey);
                run.SetValue(Name, $"\"{ExePath}\" --startup", RegistryValueKind.String);
                using var ap = Registry.CurrentUser.OpenSubKey(ApprovedKey, true);
                ap?.DeleteValue(Name, false);
            }
            else
            {
                using var run = Registry.CurrentUser.OpenSubKey(RunKey, true);
                run?.DeleteValue(Name, false);
                using var ap = Registry.CurrentUser.OpenSubKey(ApprovedKey, true);
                ap?.DeleteValue(Name, false);
            }
            return IsEnabled() == on;
        }
        catch { return false; }
    }
#endif
}
