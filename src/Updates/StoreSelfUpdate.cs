namespace MoveIt;

// Phase 14: Move It's OWN updates in the Microsoft Store edition. The Store distributes and installs the update (policy and design: no in-app installer download in the Store
// edition, StoreFeature.GitHubUpdater stays off). Move It only (1) asks the Store whether an update of this app exists, (2) tells the person, once per version, and
// (3) after the person presses the button, asks the Store to download and install it (Windows.Services.Store.StoreContext). Nothing is installed without that press.
// It does not update other programs: Store apps update through the Store itself, drivers through Windows Update (see docs/store/PHASE14_STARTUP_UPDATES.md).
// Written, NOT compiled, NOT tested against the real Store.
public enum StoreUpdateState { Unsupported, Unknown, UpToDate, Available, Done, Cancelled, Failed }

public sealed record StoreUpdateResult(StoreUpdateState State, string Version, string Text);

public static class StoreSelfUpdate
{
    /// pure (testable): the once-a-day rule, the same shape as the other automatic work (never twice on one calendar day, at least 12 h apart)
    public static bool Due(DateTime last, DateTime now) => last.Date < now.Date && (now - last).TotalHours >= 12;

    /// pure (testable): tell the person about a version once, not at every check
    public static bool ShouldNotify(StoreUpdateState state, string version, string alreadyToldVersion) =>
        state == StoreUpdateState.Available && version.Length > 0 && !string.Equals(version, alreadyToldVersion, StringComparison.Ordinal);

    /// pure (testable): plain words, no codes. An unknown answer is never "up to date".
    public static string Say(StoreUpdateState s, string version, string current) => s switch
    {
        StoreUpdateState.UpToDate => $"You have the latest version ({current}).",
        StoreUpdateState.Available => version.Length > 0 ? $"Version {version} is available in the Microsoft Store (you have {current})." : $"A newer version is available in the Microsoft Store (you have {current}).",
        StoreUpdateState.Done => "The Microsoft Store finished the update. Move It may restart to use it.",
        StoreUpdateState.Cancelled => "The update was cancelled. Nothing was changed.",
        StoreUpdateState.Unsupported => "Checking for updates here is only possible in the Microsoft Store edition.",
        StoreUpdateState.Unknown => "The Microsoft Store did not answer, so Move It cannot say whether there is an update. Check your internet and try again, or open the Microsoft Store > Library.",
        _ => "The Microsoft Store could not finish the update. Open the Microsoft Store > Library and press Get updates.",
    };

#if STORE_BUILD
    static IReadOnlyList<Windows.Services.Store.StorePackageUpdate>? found;

    static Windows.Services.Store.StoreContext Context(IntPtr hwnd)
    {
        var c = Windows.Services.Store.StoreContext.GetDefault();
        WinRT.Interop.InitializeWithWindow.Initialize(c, hwnd);   // a desktop app must give the Store its window
        return c;
    }

    /// read only: asks the Store for updates of this app (and its optional packages). Installs nothing.
    public static async Task<StoreUpdateResult> CheckAsync(IntPtr hwnd)
    {
        try
        {
            var list = await Context(hwnd).GetAppAndOptionalStorePackageUpdatesAsync();
            found = list;
            if (list.Count == 0) return new(StoreUpdateState.UpToDate, "", Say(StoreUpdateState.UpToDate, "", AppInfo.Version));
            var v = list[0].Package.Id.Version; string ver = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
            return new(StoreUpdateState.Available, ver, Say(StoreUpdateState.Available, ver, AppInfo.Version));
        }
        catch { found = null; return new(StoreUpdateState.Unknown, "", Say(StoreUpdateState.Unknown, "", AppInfo.Version)); }   // for example a copy that did not come from the Store
    }

    /// only after the person pressed "Update from the Microsoft Store" and confirmed. The Store downloads and installs; Windows may close Move It to finish.
    public static async Task<StoreUpdateResult> InstallAsync(IntPtr hwnd, IProgress<double>? progress = null)
    {
        var list = found; if (list == null || list.Count == 0) return new(StoreUpdateState.Unknown, "", Say(StoreUpdateState.Unknown, "", AppInfo.Version));
        try
        {
            var op = Context(hwnd).RequestDownloadAndInstallStorePackageUpdatesAsync(list);
            op.Progress = (_, p) => { try { progress?.Report(p.TotalDownloadProgress * 100); } catch { } };
            var r = await op;
            return r.OverallState switch
            {
                Windows.Services.Store.StorePackageUpdateState.Completed => new(StoreUpdateState.Done, "", Say(StoreUpdateState.Done, "", AppInfo.Version)),
                Windows.Services.Store.StorePackageUpdateState.Canceled => new(StoreUpdateState.Cancelled, "", Say(StoreUpdateState.Cancelled, "", AppInfo.Version)),
                _ => new(StoreUpdateState.Failed, "", Say(StoreUpdateState.Failed, "", AppInfo.Version)),
            };
        }
        catch { return new(StoreUpdateState.Failed, "", Say(StoreUpdateState.Failed, "", AppInfo.Version)); }
    }
#else
    public static Task<StoreUpdateResult> CheckAsync(IntPtr hwnd) => Task.FromResult(new StoreUpdateResult(StoreUpdateState.Unsupported, "", Say(StoreUpdateState.Unsupported, "", AppInfo.Version)));
    public static Task<StoreUpdateResult> InstallAsync(IntPtr hwnd, IProgress<double>? progress = null) => CheckAsync(hwnd);
#endif
}
