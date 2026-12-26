using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace MoveIt;

// One-click bulk install (Ninite style), logic only, no screen code. Used by "Install and restore apps" and by the Android app match.
//  - one app after the other (Windows runs only one MSI installer at a time)
//  - winget's own --silent switch: each package's manifest says what "silent" means for its installer. Move It never invents installer switches.
//  - package terms are accepted only for the ids the person saw and agreed to on the consent screen
//  - "Installed" is only said after "winget list" finds the app
// Some installers ignore silent mode or need the person: winget cannot promise otherwise, and neither does Move It.

// Unverified: the installer reported success but "winget list" does not show the app (or winget did not answer). Never counted as installed.
public enum BulkState { Waiting, Running, Installed, Already, Restart, NeedsManual, NeedsAdmin, Failed, Cancelled, NotStarted, Unverified }

/// Silent = no installer window. Progress = winget's default: the installer shows only its progress (and may raise a Windows permission prompt). Used for Retry.
public enum BulkMode { Silent, Progress }

public sealed class BulkJob
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Source { get; init; } = "winget";      // "winget" or "msstore"
    public string? Version { get; set; }                 // old laptop's version, tried first
    public bool FromCatalog { get; init; }               // came from "Popular apps" (BulkCatalog), not from the old laptop's list
    public bool RetryPending { get; set; }               // the person pressed Retry; shown as "Retry pending" until it starts
    public BulkState State { get; set; } = BulkState.Waiting;
    public string Note { get; set; } = "";
    public int? Code { get; set; }
    public bool Done => State is BulkState.Installed or BulkState.Already or BulkState.Restart;
    public bool CanRetry => State is BulkState.Failed or BulkState.NeedsAdmin or BulkState.Cancelled or BulkState.NotStarted or BulkState.Unverified;
}

public static class BulkPlan
{
    static readonly Regex VersionRx = new(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,63}$", RegexOptions.Compiled);

    /// pure (testable): may this job run inside the one elevated batch? Which installers refuse administrator rights is data of the catalog (BulkCatalog),
    /// not a second list here. Anything the catalog does not know is caught by exit code 0x8A150056.
    public static bool CanElevate(BulkJob j) => j.Source == "winget" && !BulkCatalog.RefusesElevation(j.Id);

    /// pure (testable): the same package twice (restore list plus "Popular apps", or two spellings of one id) is installed once. Keeps the first, edits the list in place,
    /// returns how many were dropped. A dropped duplicate keeps its Waiting state, so the callers only look at the list they pass.
    public static int RemoveDuplicates(List<BulkJob> jobs)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return jobs.RemoveAll(j => !seen.Add(j.Source + "/" + j.Id));
    }

    /// pure (testable): may this edition install this job? Catalog jobs are refused in the Store edition (policy 10.2.3). The old laptop's apps are not.
    public static bool AllowedInEdition(BulkJob j, bool store) => !j.FromCatalog || StoreEdition.CatalogShown(store);

    /// pure (testable): the words shown for a state. Only Installed and Already say "installed".
    public static string Label(BulkState s, bool retryPending = false) => s switch
    {
        BulkState.Waiting => retryPending ? "Retry pending" : "Waiting", BulkState.Running => "Installing…", BulkState.Installed => "Installed", BulkState.Already => "Already installed",
        BulkState.Restart => "Installed, restart needed", BulkState.NeedsManual => "Needs you", BulkState.NeedsAdmin => "Needs administrator",
        BulkState.Cancelled => "Cancelled", BulkState.NotStarted => "Skipped", BulkState.Unverified => "Finished, not confirmed", _ => "Failed"
    };

    /// pure (testable): the counters of the progress window and the summary, all from the states
    public static (int Installed, int NotConfirmed, int NotInstalled, int Remaining) Counts(IReadOnlyCollection<BulkJob> jobs)
    {
        int remaining = jobs.Count(x => x.State is BulkState.Waiting or BulkState.Running);
        int ok = jobs.Count(x => x.Done), unconfirmed = jobs.Count(x => x.State == BulkState.Unverified);
        return (ok, unconfirmed, jobs.Count - remaining - ok - unconfirmed, remaining);
    }

    /// pure (testable): Retry never installs blindly. If winget already lists the app, the answer is that state (an unconfirmed install becomes Installed,
    /// anything else Already installed). null = not listed, so it is installed again.
    public static BulkState? RetryDecision(BulkState before, WgState listed) =>
        listed != WgState.Installed ? null : before == BulkState.Unverified ? BulkState.Installed : BulkState.Already;

    /// pure (testable): what "winget list" found after an install that exited with success. Only a listed app is "Installed".
    public static BulkState AfterVerify(WgState listed) => listed == WgState.Installed ? BulkState.Installed : BulkState.Unverified;

    /// pure (testable): the winget command line of one job. Every value is checked first, so nothing from another laptop can add an argument.
    public static List<string> Args(BulkJob j, BulkMode mode, string? version)
    {
        if (!Winget.ValidId(j.Id)) throw new ArgumentException("Not a winget package id.");
        if (j.Source is not ("winget" or "msstore")) throw new ArgumentException("Unknown package source.");
        var a = new List<string> { "install", "--id", j.Id, "--exact", "--source", j.Source };
        if (mode == BulkMode.Silent) a.Add("--silent");
        a.AddRange(new[] { "--disable-interactivity", "--accept-source-agreements", "--accept-package-agreements", "--no-upgrade" });
        if (version != null && VersionRx.IsMatch(version)) a.AddRange(new[] { "--version", version });
        return a;
    }

    /// pure (testable): what an exit code means. Installed here still has to be confirmed with "winget list".
    public static BulkState Classify(int code) => code == 0 ? BulkState.Installed : unchecked((uint)code) switch
    {
        0x8A150061 or 0x8A15002B or 0x8A15010D => BulkState.Already,
        0x8A150109 or 0x8A15010B => BulkState.Restart,
        0x8A150019 => BulkState.NeedsAdmin,
        0x8A150010 or 0x8A150014 or 0x8A150056 => BulkState.NeedsManual,
        _ when Winget.PersonStopped(code) => BulkState.Cancelled,
        _ => BulkState.Failed
    };
}

public static class BulkEngine
{
    const int ProhibitsElevation = unchecked((int)0x8A150056);
    static readonly TimeSpan PerApp = TimeSpan.FromMinutes(30);
    const int MaxBatch = 120;   // an upper bound only: FitBatch shrinks it to what really fits in one command line

    /// null = winget is ready, otherwise what to tell the person. --disable-interactivity needs App Installer 1.4 or newer.
    public static async Task<string?> WingetProblem(CancellationToken ct)
    {
        var r = await Winget.RunAsync(new[] { "--version" }, TimeSpan.FromSeconds(30), ct);
        var m = Regex.Match(r.Text, @"v(\d+)\.(\d+)");
        if (r.Code != 0 || !m.Success) return "Windows Package Manager did not start. Install or update \"App Installer\" from the Microsoft Store, then try again.";
        int major = int.Parse(m.Groups[1].Value), minor = int.Parse(m.Groups[2].Value);
        return major > 1 || (major == 1 && minor >= 6) ? null : "Windows Package Manager on this laptop is too old for one-click installs. Update \"App Installer\" from the Microsoft Store, then try again.";
    }

    /// Where a person can read a package's terms: its License Url, else its manifest in Microsoft's community repository.
    public static async Task<Uri> TermsLink(BulkJob j, CancellationToken ct)
    {
        if (j.Source == "msstore") return new Uri("https://apps.microsoft.com/detail/" + Uri.EscapeDataString(j.Id));
        var r = await Winget.RunAsync(new[] { "show", "--id", j.Id, "--exact", "--source", "winget", "--accept-source-agreements", "--disable-interactivity" }, TimeSpan.FromSeconds(30), ct);
        var m = Regex.Match(r.Text, @"^\s*License Url\s*:\s*(https://\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);   // English Windows only
        return m.Success && Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out var u) ? u : ManifestLink(j.Id);
    }

    /// pure (testable): the package's folder in github.com/microsoft/winget-pkgs
    public static Uri ManifestLink(string id) =>
        new("https://github.com/microsoft/winget-pkgs/tree/master/manifests/" + char.ToLowerInvariant(id[0]) + "/" + string.Join("/", id.Split('.').Select(Uri.EscapeDataString)));

    /// Can this person turn one UAC "Yes" into an elevated batch for their OWN account? A standard user would type another account's password,
    /// and per-user apps would then land in that other account, so the batch is not offered to them.
    public static bool AccountCanElevate()
    {
        try { using var me = WindowsIdentity.GetCurrent(); return me.Claims.Any(c => c.Value == "S-1-5-32-544"); }
        catch { return false; }
    }

    /// Before a Retry: ask winget whether the app is listed now. A listed app is NOT installed again; the rest are returned for a new run.
    public static async Task<List<BulkJob>> Reverify(IReadOnlyList<BulkJob> retry, Action<BulkJob> changed, Action<string> log)
    {
        var again = new List<BulkJob>();
        foreach (var j in retry)
        {
            var listed = j.Source == "winget" ? await Winget.CheckAsync(j.Id, CancellationToken.None) : WgState.Unknown;
            var now = BulkPlan.RetryDecision(j.State, listed);
            if (now == null) { j.RetryPending = true; again.Add(j); continue; }
            j.Code = null; Finish(j, now.Value, now == BulkState.Installed ? "Confirmed on the second look." : "Windows Package Manager lists it now.", changed, log);
        }
        return again;
    }

    // ---------- the queue ----------
    /// Runs every job. oneElevation: jobs that allow it run in ONE elevated batch (one Windows permission prompt); the rest run as the person.
    /// stop is looked at between apps: a running installer is never killed.
    public static async Task Run(IReadOnlyList<BulkJob> jobs, BulkMode mode, bool oneElevation, CancellationToken stop, Action<BulkJob> changed, Action<string> log)
    {
        foreach (var j in jobs) { j.State = BulkState.Waiting; j.Note = ""; j.Code = null; }
        var rest = jobs.ToList();
        if (oneElevation)
        {
            var batch = FitBatch(jobs, mode);   // the script must fit in one command line
            if (batch.Count > 0)
            {
                rest = jobs.Except(batch).ToList();
                var back = await RunElevated(batch, mode, stop, changed, log);
                rest.AddRange(back);   // refused administrator install: run again as the person
            }
        }
        foreach (var j in rest)
        {
            if (stop.IsCancellationRequested) { Finish(j, BulkState.NotStarted, "you stopped the list", changed, log); continue; }
            Start(j, changed, log);
            string? version = j.Version;
            var r = await RunOne(BulkPlan.Args(j, mode, version), log);
            if (version != null && r != null && BulkPlan.Classify(r.Value) is BulkState.Failed or BulkState.NeedsManual)
                r = await RunOne(BulkPlan.Args(j, mode, null), log);   // the old version is not offered any more: take the newest
            await Conclude(j, r, changed, log);
        }
        foreach (var j in jobs.Where(x => x.State is BulkState.Waiting)) Finish(j, BulkState.NotStarted, "not reached", changed, log);
    }

    /// pure (testable): the jobs that go into the one elevated batch: the first ones that may elevate, as many as the elevated script can hold.
    /// Long ids and versions make a script longer, so the count comes from the real encoded length, not from a fixed number. The rest run as the person.
    public static List<BulkJob> FitBatch(IReadOnlyList<BulkJob> jobs, BulkMode mode)
    {
        var eligible = jobs.Where(BulkPlan.CanElevate).Take(MaxBatch).ToList();
        const string measure = "MoveIt-bulk-00000000000000000000000000000000";   // same length as a real pipe name
        while (eligible.Count > 0 && !ElevatedPs.Fits(Script(eligible, mode, measure))) eligible.RemoveAt(eligible.Count - 1);
        return eligible;
    }

    static void Start(BulkJob j, Action<BulkJob> changed, Action<string> log) { j.RetryPending = false; j.State = BulkState.Running; log($"Installing {j.Id}"); changed(j); }
    static void Finish(BulkJob j, BulkState s, string note, Action<BulkJob> changed, Action<string> log)
    {
        j.State = s; j.Note = note;
        log($"{s}  {j.Id}" + (j.Code is int c ? $"  (exit 0x{unchecked((uint)c):X8})" : "") + (note == "" ? "" : "  " + note));
        changed(j);
    }

    // code: null = took too long, int.MinValue = could not start
    static async Task Conclude(BulkJob j, int? code, Action<BulkJob> changed, Action<string> log)
    {
        if (code == null) { Finish(j, BulkState.Failed, "It took longer than 30 minutes and was stopped. The installer may have been waiting for you.", changed, log); return; }
        if (code == int.MinValue) { Finish(j, BulkState.Failed, "winget could not be started.", changed, log); return; }
        j.Code = code;
        var s = BulkPlan.Classify(code.Value);
        var note = s switch
        {
            BulkState.Installed or BulkState.Already => "",
            BulkState.Restart => "Restart the laptop to finish.",
            _ => Plain.Winget(code.Value)
        };
        if (s == BulkState.Installed && j.Source == "winget")
        {
            // winget's own list can lag a moment behind the installer: look up to three times before saying "not confirmed"
            WgState listed = WgState.Unknown;
            for (int tryNo = 0; tryNo < 3 && listed != WgState.Installed; tryNo++)
            {
                if (tryNo > 0) await Task.Delay(TimeSpan.FromSeconds(3));
                listed = await Winget.CheckAsync(j.Id, CancellationToken.None);
            }
            s = BulkPlan.AfterVerify(listed);
            if (s == BulkState.Unverified) note = listed == WgState.Unknown
                ? "The installer finished, but Move It could not ask Windows Package Manager to confirm it. Check the Start menu."
                : "The installer finished, but Windows Package Manager does not list the app. Check the Start menu before trying again.";
        }
        Finish(j, s, note, changed, log);
    }

    // winget hidden, as the current account. An installer that needs administrator permission raises its own Windows prompt where it can.
    static async Task<int?> RunOne(List<string> args, Action<string> log)
    {
        try
        {
            if (!StoreEdition.MayRunWinget) return int.MinValue;   // Store edition: not before the person agreed
            var psi = Winget.HiddenStart("winget", args);   // the one launch policy: hidden, no shell, never interactive mode
            using var p = Process.Start(psi); if (p == null) return int.MinValue;
            p.StandardInput.Close();
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            using var limit = new CancellationTokenSource(PerApp);
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return null; }
            foreach (var line in ((await o) + (await e)).Split('\r', '\n').Select(x => x.Trim()).Where(x => x.Length > 6).TakeLast(6)) log("  | " + line);
            return p.ExitCode;
        }
        catch (Exception ex) { log("  | " + ex.Message); return int.MinValue; }
    }

    // ---------- one elevated batch ----------
    /// pure (testable): the whole script of the elevated PowerShell. The list is fixed here; over the pipe it accepts only "stop".
    /// winget.exe is taken from its admin-only package folder, not from the user-writable alias in %LOCALAPPDATA%.
    public static string Script(IReadOnlyList<BulkJob> jobs, BulkMode mode, string pipe)
    {
        var sb = new StringBuilder();
        sb.Append("$ErrorActionPreference='Stop'\n");
        sb.Append("$c=New-Object IO.Pipes.NamedPipeClientStream('.',").Append(ElevatedPs.Q(pipe)).Append(",'InOut','Asynchronous')\n$c.Connect(30000)\n");
        sb.Append("$r=New-Object IO.StreamReader($c)\n$w=New-Object IO.StreamWriter($c)\n$w.AutoFlush=$true\n$stop=$r.ReadLineAsync()\n");
        sb.Append("$pkg=Get-AppxPackage -Name Microsoft.DesktopAppInstaller | Where-Object {$_.SignatureKind -ne 'None'} | Sort-Object {[version]$_.Version} | Select-Object -Last 1\n");
        sb.Append("if(-not $pkg){$w.WriteLine('nowinget');exit 1}\n$wg=Join-Path $pkg.InstallLocation 'winget.exe'\n");
        sb.Append("function Run($a){$s=New-Object Diagnostics.ProcessStartInfo($wg,$a);$s.UseShellExecute=$false;$s.CreateNoWindow=$true;$p=[Diagnostics.Process]::Start($s);if(-not $p.WaitForExit(")
          .Append((int)PerApp.TotalMilliseconds).Append(")){& taskkill.exe /T /F /PID $p.Id | Out-Null;return 'timeout'};return $p.ExitCode}\n");
        var template = string.Join(" ", BulkPlan.Args(new BulkJob { Id = "Id.Placeholder", Name = "" }, mode, null)).Replace("Id.Placeholder", "{0}");
        sb.Append("$t=").Append(ElevatedPs.Q(template)).Append('\n');
        sb.Append("function Job($i,$id,$v){if($stop.IsCompleted){return};$w.WriteLine(\"start $i\");try{$a=$t -f $id;if($v){$x=Run \"$a --version $v\";if(\"$x\" -ne '0' -and \"$x\" -ne 'timeout'){$x=Run $a}}else{$x=Run $a}}catch{$x='nostart'};$w.WriteLine(\"end $i $x\")}\n");
        for (int i = 0; i < jobs.Count; i++)
        {
            var j = jobs[i];
            var args = BulkPlan.Args(j, mode, j.Version);   // checks the id, the source and the version
            sb.Append("Job ").Append(i).Append(' ').Append(ElevatedPs.Q(j.Id)).Append(' ').Append(ElevatedPs.Q(args.Contains("--version") ? j.Version! : "")).Append('\n');
        }
        sb.Append("$w.WriteLine('done')\n");
        return sb.ToString();
    }

    // Returns the jobs that must run again without elevation.
    static async Task<List<BulkJob>> RunElevated(List<BulkJob> jobs, BulkMode mode, CancellationToken stop, Action<BulkJob> changed, Action<string> log)
    {
        var again = new List<BulkJob>();
        var name = "MoveIt-bulk-" + Guid.NewGuid().ToString("N");
        void All(BulkState s, string note) { foreach (var j in jobs.Where(x => x.State is BulkState.Waiting or BulkState.Running)) Finish(j, s, note, changed, log); }
        try
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            Process? p;
            string script = Script(jobs, mode, name);
            try { p = await Task.Run(() => AdminGate.Start(AdminOp.BulkInstall, script)); }   // the permission window blocks this call: keep the screen alive
            catch (System.ComponentModel.Win32Exception) { All(BulkState.Cancelled, "Windows permission was not given."); return again; }
            if (p == null) { All(BulkState.Failed, "The administrator step could not be started. Nothing was installed by it. Try again."); return again; }   // refused by AdminGate (another administrator step is running, or this edition does not allow it)
            using (p)
            {
                using (var wait = new CancellationTokenSource(TimeSpan.FromMinutes(1))) await pipe.WaitForConnectionAsync(wait.Token);
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1024, true);
                var writer = new StreamWriter(pipe, new UTF8Encoding(false), 64, true) { AutoFlush = true };
                using var reg = stop.Register(() => { try { _ = writer.WriteLineAsync("stop"); } catch { } });
                while (true)
                {
                    using var quiet = new CancellationTokenSource(PerApp * 2 + TimeSpan.FromMinutes(2));
                    var line = await reader.ReadLineAsync(quiet.Token);
                    if (line == null || line == "done") break;
                    if (line == "nowinget") { log("winget not found for the administrator step: running without it"); foreach (var w in jobs) { w.State = BulkState.Waiting; again.Add(w); } return again; }
                    var part = line.Split(' ');
                    if (part.Length < 2 || !int.TryParse(part[1], out var i) || i < 0 || i >= jobs.Count) continue;
                    var j = jobs[i];
                    if (part[0] == "start") { Start(j, changed, log); continue; }
                    if (part[0] != "end" || part.Length < 3) continue;
                    int? code = part[2] == "timeout" ? null : int.TryParse(part[2], out var n) ? n : int.MinValue;
                    if (code is ProhibitsElevation or int.MinValue) { j.State = BulkState.Waiting; again.Add(j); log($"{j.Id} could not run as administrator: will run without it"); changed(j); }
                    else await Conclude(j, code, changed, log);
                }
            }
        }
        catch (Exception ex) { log("Administrator batch: " + ex.Message); All(BulkState.Failed, "The administrator step stopped. Try again."); return again; }
        foreach (var j in jobs.Where(x => !again.Contains(x) && x.State is BulkState.Waiting or BulkState.Running))
            Finish(j, stop.IsCancellationRequested ? BulkState.NotStarted : BulkState.Failed, stop.IsCancellationRequested ? "you stopped the list" : "The administrator step ended early.", changed, log);
        return again;
    }
}
