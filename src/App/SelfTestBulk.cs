namespace MoveIt;

// Self-check for one-click bulk install (BulkInstall.cs). Pure logic: nothing is started or installed.
public static partial class SelfTest
{
    static string? BulkCheck()
    {
        var job = new BulkJob { Id = "Mozilla.Firefox", Name = "Firefox" };
        var silent = BulkPlan.Args(job, BulkMode.Silent, null);
        foreach (var need in new[] { "--silent", "--exact", "--disable-interactivity", "--accept-package-agreements", "--no-upgrade" })
            if (!silent.Contains(need)) return "silent install lacks " + need;
        if (silent.Contains("--interactive")) return "a bulk install must never open setup wizards";
        if (BulkPlan.Args(job, BulkMode.Progress, null).Contains("--silent")) return "the retry mode must show progress";
        if (BulkPlan.Args(job, BulkMode.Silent, "1.0 & calc").Contains("--version")) return "an unsafe version was passed on";
        foreach (var bad in new[] { new BulkJob { Id = "x & calc", Name = "x" }, new BulkJob { Id = "Good.Id", Name = "x", Source = "evil" } })
        {
            try { BulkPlan.Args(bad, BulkMode.Silent, null); return "an unsafe job was accepted"; }
            catch (ArgumentException) { }
        }
        if (BulkPlan.Classify(0) != BulkState.Installed || BulkPlan.Classify(unchecked((int)0x8A150061)) != BulkState.Already) return "success codes are wrong";
        if (BulkPlan.Classify(unchecked((int)0x8A150056)) != BulkState.NeedsManual || BulkPlan.Classify(unchecked((int)0x8A150019)) != BulkState.NeedsAdmin) return "elevation codes are wrong";
        if (BulkPlan.Classify(unchecked((int)0x8A15010C)) != BulkState.Cancelled || BulkPlan.Classify(1603) != BulkState.Failed) return "a cancel or failure was read wrongly";
        if (BulkPlan.CanElevate(new BulkJob { Id = "Spotify.Spotify", Name = "Spotify" }) || !BulkPlan.CanElevate(job)) return "elevation choice is wrong";
        var script = BulkEngine.Script(new[] { job }, BulkMode.Silent, "MoveIt-bulk-test");
        if (!script.Contains("'install --id {0} --exact --source winget --silent") || !script.Contains("Job 0 'Mozilla.Firefox'")) return "the elevated script lacks the job";
        if (script.Contains("LOCALAPPDATA") || script.Contains("Invoke-Expression")) return "the elevated script must not use user-writable programs or run received text";
        if (BulkEngine.ManifestLink("Mozilla.Firefox").AbsolutePath != "/microsoft/winget-pkgs/tree/master/manifests/m/Mozilla/Firefox") return "terms link is wrong";
        if (BulkCatalog.Problems().Count > 0) return "the app list is unsound: " + BulkCatalog.Problems()[0];
        if (!BulkCatalog.RefusesElevation("spotify.spotify") || BulkCatalog.RefusesElevation("Mozilla.Firefox")) return "the catalog's elevation data is wrong";
        if (BulkPlan.AfterVerify(WgState.Installed) != BulkState.Installed || BulkPlan.AfterVerify(WgState.Unknown) != BulkState.Unverified || BulkPlan.AfterVerify(WgState.Installable) != BulkState.Unverified) return "verification must only confirm a listed app";
        if (!new BulkJob { Id = "x", Name = "x", State = BulkState.Unverified }.CanRetry || new BulkJob { Id = "x", Name = "x", State = BulkState.Unverified }.Done) return "an unconfirmed install is neither done nor final";
        var dup = new List<BulkJob> { job, new BulkJob { Id = "mozilla.firefox", Name = "Firefox again" }, new BulkJob { Id = "Git.Git", Name = "Git" } };
        if (BulkPlan.RemoveDuplicates(dup) != 1 || dup.Count != 2) return "a package was queued twice";
        var many = Enumerable.Range(0, 200).Select(i => new BulkJob { Id = "Publisher.LongPackageName" + i + ".Edition.X64", Name = "n", Version = "10.20.30.40.50.60.70.80.90.100." + i }).ToList();
        var fit = BulkEngine.FitBatch(many, BulkMode.Silent);
        if (fit.Count == 0 || fit.Count > 120 || !ElevatedPs.Fits(BulkEngine.Script(fit, BulkMode.Silent, "MoveIt-bulk-00000000000000000000000000000000"))) return "the elevated batch does not fit one command line";
        if (fit.Count < many.Count && ElevatedPs.Fits(BulkEngine.Script(many.Take(fit.Count + 1).ToList(), BulkMode.Silent, "MoveIt-bulk-00000000000000000000000000000000")) && fit.Count < 120) return "the elevated batch is smaller than it needs to be";
        if (StoreEdition.CatalogShown(true) || !StoreEdition.CatalogShown(false)) return "the Store edition must not show the Popular apps list";
        return null;
    }

    // Phase 4.2 rules. BEHAVIOURAL = the real code is called with fixed inputs (pure functions; nothing is started, installed or deleted, no administrator needed).
    // STRUCTURAL = it checks how the pieces are put together, not what Windows does with them. Nothing here proves how a real installer behaves.
    static string? BulkRulesCheck()
    {
        var restoreJob = new BulkJob { Id = "Git.Git", Name = "Git" };
        var catalogJob = new BulkJob { Id = "Mozilla.Firefox", Name = "Firefox", FromCatalog = true };

        // BEHAVIOURAL: the Store edition offers and installs no catalog app; the old laptop's apps and the Setup edition keep working
        if (BulkCatalog.For(true).Count != 0 || BulkCatalog.For(false).Count != BulkCatalog.Entries.Length || BulkCatalog.Entries.Length == 0) return "the Popular apps list is not gated by edition";
        if (BulkPlan.AllowedInEdition(catalogJob, true) || !BulkPlan.AllowedInEdition(restoreJob, true) || !BulkPlan.AllowedInEdition(catalogJob, false)) return "the Store edition gate lets a catalog app through or blocks the old laptop's apps";
        if (!BulkCatalog.Entries[0].ToJob().FromCatalog) return "a catalog job does not say where it came from";
        if (!StoreEdition.Allows(StoreFeature.WingetInstall, true) || StoreEdition.Allows(StoreFeature.BulkElevation, true) || StoreEdition.Allows(StoreFeature.DriverInstall, true)) return "the Store edition entry points are wrong";
        if (!StoreEdition.Allows(StoreFeature.BulkElevation, false) || StoreEdition.State(StoreFeature.AppUpdater, false) != FeatureState.Full) return "the Setup edition lost a capability";

        // BEHAVIOURAL: one package once, by package id (never by display name)
        var q = new List<BulkJob> { restoreJob, new BulkJob { Id = "GIT.git", Name = "Git (again)" }, new BulkJob { Id = "Git.GitLFS", Name = "Git" }, new BulkJob { Id = "Git.Git", Name = "Git", Source = "msstore" } };
        if (BulkPlan.RemoveDuplicates(q) != 1 || q.Count != 3 || q[0] != restoreJob) return "queue uniqueness is wrong (same id twice, or different packages merged)";

        // BEHAVIOURAL: states and words
        if (BulkPlan.Label(BulkState.Unverified) != "Finished, not confirmed" || BulkPlan.Label(BulkState.Failed) != "Failed" || BulkPlan.Label(BulkState.Waiting, true) != "Retry pending" || BulkPlan.Label(BulkState.NotStarted) != "Skipped") return "a state label is wrong";
        foreach (BulkState s in Enum.GetValues<BulkState>())
            if (s is not (BulkState.Installed or BulkState.Already or BulkState.Restart) && BulkPlan.Label(s).Contains("nstalled", StringComparison.Ordinal) && s != BulkState.Running) return "a state that is not installed says installed: " + s;
        if (new BulkJob { Id = "x", Name = "x", State = BulkState.Unverified }.Done) return "an unconfirmed install counts as done";
        var mix = new[] { Job(BulkState.Installed), Job(BulkState.Already), Job(BulkState.Unverified), Job(BulkState.Failed), Job(BulkState.Waiting), Job(BulkState.Running), Job(BulkState.NotStarted) };
        var c = BulkPlan.Counts(mix);
        if (c != (2, 1, 2, 2)) return "the progress counters do not match the states";

        // BEHAVIOURAL: Retry looks first, installs only what is not listed
        if (BulkPlan.RetryDecision(BulkState.Unverified, WgState.Installed) != BulkState.Installed || BulkPlan.RetryDecision(BulkState.Failed, WgState.Installed) != BulkState.Already) return "retry does not trust a listed app";
        if (BulkPlan.RetryDecision(BulkState.Unverified, WgState.Installable) != null || BulkPlan.RetryDecision(BulkState.Failed, WgState.Unknown) != null) return "retry skips an app that is not listed";

        // BEHAVIOURAL: the launch policy builds hidden, shell-free, never interactive commands (it only builds them: nothing is started)
        foreach (var mode in new[] { BulkMode.Silent, BulkMode.Progress })
        {
            var psi = Winget.HiddenStart("winget", BulkPlan.Args(restoreJob, mode, null));
            if (psi.UseShellExecute || !psi.CreateNoWindow || !psi.RedirectStandardOutput || !psi.RedirectStandardInput || psi.ArgumentList.Contains("--interactive")) return "the install launch is not hidden and shell-free";
        }
        var upd = Winget.HiddenStart("winget", new[] { "upgrade", "--id", "Git.Git", "--exact", "--source", "winget", "--silent", "--disable-interactivity" });
        if (upd.UseShellExecute || !upd.CreateNoWindow) return "the update launch is not hidden and shell-free";
        try { Winget.HiddenStart("winget", new[] { "upgrade", "--id", "Git.Git", "--interactive" }); return "interactive winget was accepted"; } catch (ArgumentException) { }
        try { Winget.HiddenStart("winget", new[] { "install", "-i" }); return "interactive winget (-i) was accepted"; } catch (ArgumentException) { }

        // BEHAVIOURAL: the elevated channel keeps its checks and its size limit
        try { BulkEngine.Script(new[] { new BulkJob { Id = "x & calc", Name = "x" } }, BulkMode.Silent, "MoveIt-bulk-test"); return "the elevated script accepted an unsafe id"; } catch (ArgumentException) { }
        var longJobs = Enumerable.Range(0, 120).Select(i => new BulkJob { Id = "Publisher.VeryLongPackageName" + i + ".Edition.X64", Name = "n", Version = "1.2.3.4.5.6.7.8.9.10.11.12.13.14.15.16.17.18.19.20." + i }).ToList();
        var batch = BulkEngine.FitBatch(longJobs, BulkMode.Silent);
        if (batch.Count == 0 || batch.Count > 120 || !ElevatedPs.Fits(BulkEngine.Script(batch, BulkMode.Silent, "MoveIt-bulk-00000000000000000000000000000000"))) return "the elevated batch is not sized by the command-line limit";
        if (BulkEngine.FitBatch(new[] { new BulkJob { Id = "Spotify.Spotify", Name = "Spotify" }, new BulkJob { Id = "Some.Store", Name = "s", Source = "msstore" } }, BulkMode.Silent).Count != 0) return "an app that cannot run elevated went into the elevated batch";
        return null;

        static BulkJob Job(BulkState s) => new() { Id = "A.B", Name = "n", State = s };
    }
}
