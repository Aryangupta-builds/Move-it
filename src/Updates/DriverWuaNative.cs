namespace MoveIt;

// Phase 6 (Store edition): driver update DISCOVERY through the Windows Update Agent (WUA) COM API, called directly: no PowerShell.
// The same source as Settings > Windows Update > Optional updates, so only drivers that Microsoft published for this exact hardware are listed.
// Microsoft documents IUpdateSearcher and IUpdateSession as available to standard users (Administrator, Power User and User groups), so no administrator
// permission is needed to look. Downloading needs Administrator / Power User and installing needs Administrator: this class does neither (it never calls
// CreateUpdateDownloader or CreateUpdateInstaller). Installing is left to Windows Update itself (see DriverUpdatesUi: "Open Windows Update").
public static class DriverWuaNative
{
    static T Try<T>(Func<T> f, T fallback) { try { return f(); } catch { return fallback; } }

    /// Looks for driver updates (visible and hidden). Honours the Windows setting that leaves drivers out of Windows Update and the person's ignore list.
    /// Throws with a readable message when Windows Update cannot be asked.
    public static async Task<DriverScan> ScanAllAsync(CancellationToken ct)
    {
        if (DriverPolicy.UpdatesDisabledNative()) return new(new(), new(), true);
        var installed = new List<HardwareDevice>();
        try { installed = await Task.Run(() => DriverInventory.Read(ct), ct); } catch (OperationCanceledException) { throw; } catch { }   // without it the page just shows no "installed now" version
        var ignoreIds = DriverIgnore.Load();
        // the WUA search is one blocking COM call that cannot be cancelled from here: the wait ends on cancel or time-out, the call finishes on its own thread
        var task = Task.Run(() => Search(installed, ignoreIds), CancellationToken.None);
        try { return await task.WaitAsync(TimeSpan.FromMinutes(4), ct); }
        catch (TimeoutException) { throw new TimeoutException("Windows Update did not answer in time. Check your internet connection and try again."); }
    }

    static DriverScan Search(List<HardwareDevice> installed, HashSet<string> ignoreIds)
    {
        var t = Type.GetTypeFromProgID("Microsoft.Update.Session") ?? throw new InvalidOperationException("Windows Update is not available on this PC.");
        dynamic session = Activator.CreateInstance(t) ?? throw new InvalidOperationException("Windows Update could not be started.");
        dynamic searcher = session.CreateUpdateSearcher();
        var offered = new List<DriverItem>(); var ignored = new List<DriverItem>();
        foreach (int hidden in new[] { 0, 1 })
        {
            dynamic found;
            try { found = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=" + hidden); }
            catch when (hidden == 1) { continue; }   // the hidden list is a bonus; the visible list must work
            int n = Try<int>(() => found.Updates.Count, 0);
            for (int i = 0; i < n; i++)
            {
                dynamic u = found.Updates.Item(i);
                string id = Try<string>(() => (string)u.Identity.UpdateID, "");
                if (!System.Guid.TryParse(id, out _)) continue;   // only a real update id is ever kept
                string hw = Try<string>(() => (string)u.DriverHardwareID, "");
                string date = Try<string>(() => ((DateTime)u.DriverVerDate).ToString("yyyy-MM-dd"), "");
                long size = Try<long>(() => (long)(decimal)u.MaxDownloadSize, 0);
                var cur = installed.FirstOrDefault(d => DriverFacts.HardwareMatches(d.HardwareIds, hw));
                var item = new DriverItem(id, Try<string>(() => (string)u.Title, ""), Try<string>(() => (string)u.DriverManufacturer, ""), Try<string>(() => (string)u.DriverModel, ""),
                    Try<string>(() => (string)u.DriverClass, ""), date, size, Try<string>(() => (string)u.DriverProvider, ""), cur?.DriverVersion ?? "", cur?.DriverDate ?? "", hidden == 1);
                if (hidden == 1 || ignoreIds.Contains(id)) ignored.Add(item); else offered.Add(item);
            }
        }
        return new(offered, ignored, false);
    }
}
