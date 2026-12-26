using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoveIt;

// Safer driver installs. Sits on top of DriverEngine (Drivers.cs) and DriverPolicy.cs; it does not replace them.
//  1. Preflight: checks BEFORE the Windows question is shown (restart already pending, Windows Update service switched off, battery low,
//     disk nearly full). A blocking problem stops the install with one clear sentence; a warning is only shown as the first progress line.
//  2. Risk label per driver: Normal / Careful (screen, network, Bluetooth, chipset: may flicker or drop the connection) / High (BIOS, firmware,
//     storage controller). The automatic mode installs Normal and Careful and never touches High; those are left for the person.
//  3. Backup: for every driver that will be replaced, the INF package that is installed now is exported (pnputil /export-driver) into
//     %LocalAppData%\MoveIt\driver-backups\<time>\. Only the packages that are about to change, so it stays small. Drivers built into Windows
//     cannot be exported; for those the restore point is the way back.
//  4. One driver at a time (download, install, result), so one bad driver does not stop the others, and the page shows live steps.
//  5. History: what was installed, from which version, and the result, in %LocalAppData%\MoveIt\driver-history.json.
// Everything except the elevated script is plain logic and is covered by the self-test (SelfTestDriverGuard.cs).

public enum DriverRisk { Normal, Careful, High }
public sealed record DriverRiskInfo(DriverRisk Level, string Note);
public sealed record DriverProgress(int Index, int Total, string Phase, string Title);
public sealed record DriverInstallOptions(bool RestorePoint = true, bool Backup = true, bool SkipPreflight = false);
public sealed record Preflight(List<string> Blockers, List<string> Warnings) { public bool Ok => Blockers.Count == 0; }
public sealed record DriverHistoryEntry(string When, string Title, string Class, string From, string Outcome, bool Reboot, string BackupDir);

public static class DriverGuard
{
    static readonly Regex UpdateId = new(@"^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$", RegexOptions.Compiled);
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt");
    static readonly string BackupRoot = Path.Combine(Root, "driver-backups");
    static readonly string HistoryFile = Path.Combine(Root, "driver-history.json");
    static readonly object HistoryGate = new();
    const int KeepBackups = 5, KeepHistory = 200;

    static string Encode(string script) => ElevatedPs.Encode(script);
    static readonly Regex SafeInfName = new(@"^[A-Za-z0-9_.\-]{1,64}\.inf$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // ---------- risk ----------

    public static DriverRiskInfo Grade(DriverItem d)
    {
        string cls = (d.Class ?? "").Trim().ToLowerInvariant();
        string text = ((d.Title ?? "") + " " + (d.Model ?? "")).ToLowerInvariant();
        if (cls == "firmware" || Regex.IsMatch(text, @"\b(bios|uefi|firmware|embedded controller|management engine)\b"))
            return new(DriverRisk.High, "Firmware. A failed update can stop the laptop from starting. Install it yourself, with the charger plugged in.");
        if (cls is "scsiadapter" or "hdc" or "diskdrive" || Regex.IsMatch(text, @"\b(rapid storage|raid|nvme controller|storage controller)\b"))
            return new(DriverRisk.High, "Storage controller. Windows starts from it, so a wrong driver can stop the laptop from starting.");
        if (cls == "display")
            return new(DriverRisk.Careful, "Graphics. The screen can flicker or go black for a few seconds.");
        if (cls is "net" or "bluetooth")
            return new(DriverRisk.Careful, "Network or Bluetooth. The connection can drop while it installs.");
        if (cls == "system")
            return new(DriverRisk.Careful, "Chipset / platform driver. A restart is usually needed.");
        return new(DriverRisk.Normal, "");
    }

    // The automatic mode installs everything except High risk drivers. Returns (install now, left for the person).
    public static (List<DriverItem> Install, List<DriverItem> Held) SplitForAuto(IEnumerable<DriverItem> offered)
    {
        var install = new List<DriverItem>(); var held = new List<DriverItem>();
        foreach (var d in offered) (Grade(d).Level == DriverRisk.High ? held : install).Add(d);
        return (install, held);
    }

    // ---------- preflight ----------

    const string PreflightScript = @"
$o=@{Reboot=$false;OnBattery=$false;Charge=100;WuStart='';Free=-1}
foreach($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending','HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'){ if(Test-Path $k){ $o.Reboot=$true } }
try { $b=Get-CimInstance Win32_Battery | Select-Object -First 1; if($b){ $o.OnBattery=($b.BatteryStatus -eq 1); $o.Charge=[int]$b.EstimatedChargeRemaining } } catch {}
try { $o.WuStart=[string](Get-Service -Name wuauserv -ErrorAction Stop).StartType } catch {}
try { $o.Free=[int64](Get-CimInstance Win32_LogicalDisk -Filter (""DeviceID='"" + $env:SystemDrive + ""'"")).FreeSpace } catch {}
ConvertTo-Json -InputObject $o -Compress
";

    // Pure: turns the script output into blockers and warnings.
    public static Preflight ParsePreflight(string json)
    {
        var pf = new Preflight(new(), new());
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            bool reboot = r.TryGetProperty("Reboot", out var a) && a.ValueKind == JsonValueKind.True;
            bool bat = r.TryGetProperty("OnBattery", out var b) && b.ValueKind == JsonValueKind.True;
            int charge = r.TryGetProperty("Charge", out var c) && c.TryGetInt32(out var ci) ? ci : 100;
            string wu = r.TryGetProperty("WuStart", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() ?? "" : "";
            long free = r.TryGetProperty("Free", out var f) && f.TryGetInt64(out var fl) ? fl : -1;
            if (reboot) pf.Blockers.Add("Windows is waiting for a restart. Restart the laptop first, then install the drivers.");
            if (wu.Equals("Disabled", StringComparison.OrdinalIgnoreCase)) pf.Blockers.Add("The Windows Update service is switched off, so drivers cannot be downloaded.");
            if (bat && charge < 25) pf.Blockers.Add($"The battery is at {charge} % and not charging. Plug in the charger first.");
            else if (bat) pf.Warnings.Add($"Running on battery ({charge} %). Plugging in the charger is safer.");
            if (free >= 0 && free < 1L << 30) pf.Blockers.Add("Less than 1 GB is free on the Windows drive. Free some space first.");
            else if (free >= 0 && free < 5L << 30) pf.Warnings.Add("Less than 5 GB is free on the Windows drive.");
        }
        catch { }   // unreadable answer = no information = do not block
        return pf;
    }

    public static async Task<Preflight> PreflightAsync(CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var x in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Encode(PreflightScript) }) psi.ArgumentList.Add(x);
            using var p = Process.Start(psi);
            if (p == null) return new(new(), new());
            var o = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromSeconds(25));
            try { await p.WaitForExitAsync(to.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; return new(new(), new()); }
            return ParsePreflight((await o).Trim());
        }
        catch (OperationCanceledException) { throw; }
        catch { return new(new(), new()); }
    }

    // ---------- result codes ----------

    // Windows Update result codes: 2 = installed, 3 = installed with errors (kept as installed, like Drivers.cs), 4 = failed, 5 = aborted.
    public static bool IsInstalled(int code) => code == 2 || code == 3;

    public static string Explain(int code, int hresult)
    {
        switch ((uint)hresult)
        {
            case 0x80240016: return "Windows is busy with another update or waits for a restart.";
            case 0x80070005: return "Access was denied.";
            case 0x80070070: return "Not enough free disk space.";
            case 0x80072EE2: case 0x80072EFD: case 0x80072EE7: return "No internet connection to Windows Update.";
            case 0x8024000B: return "It was cancelled.";
        }
        return code switch { 4 => "Windows could not install it (code 0x" + ((uint)hresult).ToString("X8") + ").", 5 => "The install was stopped.", _ => "It did not finish." };
    }

    // progress line written by the install script: STEP|index|total|phase|title
    public static DriverProgress? ParseProgressLine(string line)
    {
        var parts = line.Trim().Split('|', 5);
        if (parts.Length < 5 || parts[0] != "STEP") return null;
        return int.TryParse(parts[1], out var i) && int.TryParse(parts[2], out var n) ? new DriverProgress(i, n, parts[3], parts[4]) : null;
    }

    public static string PhaseText(DriverProgress p) => p.Phase switch
    {
        "note" => p.Title,
        "backup" => $"Saving the current driver ({p.Index} of {p.Total}): {p.Title}",
        "download" => $"Downloading ({p.Index} of {p.Total}): {p.Title}",
        "install" => $"Installing ({p.Index} of {p.Total}): {p.Title}",
        _ => $"{p.Index} of {p.Total}: {p.Title}"
    };

    // ---------- install ----------

    static string BuildInstallScript(IEnumerable<string> ids, string outFile, string progFile, string backupDir, bool restorePoint, bool backup, string userSid, IEnumerable<string> prune)
    {
        string Q(string s) => ElevatedPs.Q(s);
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference='Stop'");
        sb.AppendLine("$out=" + Q(outFile) + "; $prog=" + Q(progFile) + "; $bak=" + Q(backupDir) + "; $doBackup=" + (backup ? "$true" : "$false"));
        sb.AppendLine("function P($t){ try { Add-Content -Path $prog -Value $t -Encoding UTF8 } catch {} }");
        sb.AppendLine("function C($s){ ([string]$s) -replace '[\\|\\r\\n]',' ' }");
        sb.AppendLine("try {");
        sb.AppendLine("$ids=@(" + string.Join(",", ids.Select(Q)) + ")");
        if (restorePoint) sb.AppendLine("try { Enable-ComputerRestore -Drive \"$env:SystemDrive\\\"; Checkpoint-Computer -Description 'Move It: before driver update' -RestorePointType MODIFY_SETTINGS } catch {}");
        if (backup)
        {
            // The backup folder is made administrator-owned: only administrators and SYSTEM may write, the person may read. RestoreBackupAsync later installs
            // from it with administrator rights, so a normal process must not be able to put its own INF there. Old backups are pruned here too, because
            // the person can no longer delete them.
            sb.AppendLine("$sid=" + Q(userSid) + "; $prune=@(" + string.Join(",", prune.Select(Q)) + ")");
            sb.AppendLine(@"
try {
  $root=Split-Path -Parent $bak
  New-Item -ItemType Directory -Force -Path $root | Out-Null
  & icacls.exe $root /setowner '*S-1-5-32-544' /T /C | Out-Null
  & icacls.exe $root /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' ('*'+$sid+':(OI)(CI)RX') | Out-Null
  & icacls.exe (Join-Path $root '*') /reset /T /C | Out-Null
  foreach($n in $prune){ if($n -match '^\d{8}-\d{6}$'){ Remove-Item -LiteralPath (Join-Path $root $n) -Recurse -Force -ErrorAction SilentlyContinue } }
} catch {}");
        }
        sb.AppendLine(@"
$s=New-Object -ComObject Microsoft.Update.Session
$r=$s.CreateUpdateSearcher().Search('IsInstalled=0 and Type=''Driver'' and IsHidden=0')
$list=@(); foreach($u in $r.Updates){ if($ids -contains $u.Identity.UpdateID){ $list+=$u } }
if($list.Count -eq 0){ throw 'The selected drivers are not offered by Windows Update any more.' }
$inst=@(); try { $inst=@(Get-CimInstance Win32_PnPSignedDriver | Select-Object HardWareID,DriverVersion,InfName) } catch {}
$items=@(); $reboot=$false; $n=$list.Count; $k=0
foreach($u in $list){
  $k++; $t=C $u.Title; $code=4; $hr=0; $bdir=''; $from=''
  try {
    $hw=''; try { if($u.DriverHardwareID){ $hw=[string]$u.DriverHardwareID } } catch {}
    $m=$null; if($hw -and $inst.Count -gt 0){ $m=$inst | Where-Object { $_.HardWareID -eq $hw } | Select-Object -First 1 }
    if($m){ $from=[string]$m.DriverVersion }
    if($doBackup -and $m -and ([string]$m.InfName) -like 'oem*.inf'){
      P ('STEP|'+$k+'|'+$n+'|backup|'+$t)
      try {
        $dir=Join-Path $bak (([string]$m.InfName) -replace '\.inf$','')
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        & pnputil.exe /export-driver ([string]$m.InfName) $dir | Out-Null
        if(Get-ChildItem -Path $dir -Filter *.inf -Recurse -ErrorAction SilentlyContinue){ $bdir=$dir }
      } catch {}
    }
    if(-not $u.EulaAccepted){ $u.AcceptEula() }
    $c=New-Object -ComObject Microsoft.Update.UpdateColl; [void]$c.Add($u)
    P ('STEP|'+$k+'|'+$n+'|download|'+$t)
    $dl=$s.CreateUpdateDownloader(); $dl.Updates=$c; [void]$dl.Download()
    P ('STEP|'+$k+'|'+$n+'|install|'+$t)
    $ins=$s.CreateUpdateInstaller(); $ins.Updates=$c; $res=$ins.Install()
    $ur=$res.GetUpdateResult(0); $code=[int]$ur.ResultCode; $hr=[int]$ur.HResult
    if($res.RebootRequired){ $reboot=$true }
  } catch { $code=4; try { $hr=[int]$_.Exception.HResult } catch {} }
  $items+=[pscustomobject]@{ Title=[string]$u.Title; Class=[string]$u.DriverClass; From=$from; Code=$code; HResult=$hr; Backup=$bdir }
}
[pscustomobject]@{ Ok=$true; Reboot=$reboot; Items=$items } | ConvertTo-Json -Depth 4 -Compress | Set-Content -Path $out -Encoding UTF8
} catch { [pscustomobject]@{ Ok=$false; Error=[string]$_.Exception.Message } | ConvertTo-Json -Compress | Set-Content -Path $out -Encoding UTF8 }");
        return sb.ToString();
    }

    // Installs the chosen drivers one by one (administrator question once). progress may be null. Same result type as DriverEngine.InstallAsync.
    public static async Task<DriverResult> InstallAsync(IEnumerable<string> ids, DriverInstallOptions? opt, IProgress<DriverProgress>? progress, CancellationToken ct)
    {
        opt ??= new DriverInstallOptions();
        var good = ids.Where(i => UpdateId.IsMatch(i)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();   // only real update ids ever reach the script
        if (good.Count == 0) return new(false, false, 0, 0, "Nothing to install.", new());
        if (!opt.SkipPreflight)
        {
            var pf = await PreflightAsync(ct);
            if (!pf.Ok) return new(false, false, 0, 0, string.Join(" ", pf.Blockers), new());
            if (pf.Warnings.Count > 0) progress?.Report(new DriverProgress(0, good.Count, "note", string.Join(" ", pf.Warnings)));
        }
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string backupDir = Path.Combine(BackupRoot, stamp);
        string dir = Path.Combine(Path.GetTempPath(), "MoveIt-drv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string outFile = Path.Combine(dir, "result.json"), progFile = Path.Combine(dir, "progress.txt");   // output only: the script itself goes in the command line (ElevatedPs)
        await File.WriteAllTextAsync(progFile, "", ct);
        string script = BuildInstallScript(good, outFile, progFile, backupDir, opt.RestorePoint, opt.Backup, CurrentUserSid(), PrunableBackups(stamp));
        using var stop = new CancellationTokenSource();
        Task? poll = null;
        try
        {
            Process? p;
            try { p = AdminGate.Start(AdminOp.DriverInstall, script); }
            catch (System.ComponentModel.Win32Exception w) when (w.NativeErrorCode == 1223) { return new(false, false, 0, 0, "You did not allow Move It to make changes (Windows question was cancelled).", new()); }
            if (p == null) return new(false, false, 0, 0, "The installer could not be started.", new());
            if (progress != null) poll = Task.Run(() => PollProgress(progFile, progress, stop.Token));
            using (p)
            {
                try { await p.WaitForExitAsync(ct); }
                catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
            }
            stop.Cancel();
            if (poll != null) { try { await poll; } catch { } }
            if (!File.Exists(outFile)) return new(false, false, 0, 0, "Windows did not report a result. Open Settings > Windows Update to see what happened.", new());
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(outFile, ct));
            var root = doc.RootElement;
            if (!(root.TryGetProperty("Ok", out var ok) && ok.GetBoolean()))
                return new(false, false, 0, 0, root.TryGetProperty("Error", out var er) ? er.GetString() ?? "Unknown error" : "Unknown error", new());
            bool reboot = root.TryGetProperty("Reboot", out var rb) && rb.GetBoolean();
            int inst = 0, fail = 0; var lines = new List<string>(); var hist = new List<DriverHistoryEntry>();
            foreach (var it in root.GetProperty("Items").EnumerateArray())
            {
                string Str(string k) => it.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                int Int(string k) => it.TryGetProperty(k, out var v) && v.TryGetInt32(out var n) ? n : 0;
                int code = Int("Code"), hr = Int("HResult");
                string title = Str("Title"), was = Str("From"), bk = Str("Backup");
                bool good2 = IsInstalled(code);
                if (good2) { inst++; lines.Add("Installed: " + title + (was.Length > 0 ? " (was " + was + ")" : "")); }
                else { fail++; lines.Add("Not installed: " + title + ". " + Explain(code, hr)); }
                hist.Add(new DriverHistoryEntry(DateTime.Now.ToString("yyyy-MM-dd HH:mm"), title, Str("Class"), was, good2 ? "installed" : "failed", good2 && reboot, bk));
            }
            AddHistory(hist);
            PruneBackups();
            return new(true, reboot, inst, fail, "", lines);
        }
        finally { stop.Cancel(); try { Directory.Delete(dir, true); } catch { } }
    }

    static string CurrentUserSid()
    {
        try { var s = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? ""; if (Regex.IsMatch(s, @"^S-1-\d+(-\d+)+$")) return s; } catch { }
        return "S-1-5-32-544";   // unknown: administrators only
    }

    static List<string> PrunableBackups(string newStamp)
    {
        try
        {
            var names = Directory.Exists(BackupRoot) ? Directory.GetDirectories(BackupRoot).Select(d => Path.GetFileName(d)!).ToList() : new List<string>();
            names.Add(newStamp);
            return BackupsToDelete(names, DateTime.Now).Where(n => n != newStamp).ToList();
        }
        catch { return new(); }
    }

    static async Task PollProgress(string file, IProgress<DriverProgress> progress, CancellationToken ct)
    {
        int seen = 0;
        while (true)
        {
            bool last = ct.IsCancellationRequested;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                var all = (await sr.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                for (; seen < all.Length; seen++) { var pr = ParseProgressLine(all[seen]); if (pr != null) progress.Report(pr); }
            }
            catch { }
            if (last) return;
            try { await Task.Delay(400, ct); } catch (OperationCanceledException) { }   // one more read after the stop, then return
        }
    }

    // ---------- history and backups ----------

    public static List<DriverHistoryEntry> History()
    {
        lock (HistoryGate)
        {
            try { return File.Exists(HistoryFile) ? JsonSerializer.Deserialize(File.ReadAllText(HistoryFile), AppJson.Default.ListDriverHistoryEntry) ?? new() : new(); }
            catch { return new(); }
        }
    }

    static void AddHistory(List<DriverHistoryEntry> add)
    {
        if (add.Count == 0) return;
        lock (HistoryGate)
        {
            var all = History(); all.AddRange(add);
            if (all.Count > KeepHistory) all = all.Skip(all.Count - KeepHistory).ToList();
            try { Directory.CreateDirectory(Root); File.WriteAllText(HistoryFile, JsonSerializer.Serialize(all, AppJson.Default.ListDriverHistoryEntry)); } catch { }
        }
    }

    // Pure: which backup folders (names are yyyyMMdd-HHmmss) are too many or too old. Newest ones are kept.
    public static List<string> BackupsToDelete(IEnumerable<string> names, DateTime now)
    {
        var sorted = names.Where(n => Regex.IsMatch(n, @"^\d{8}-\d{6}$")).OrderByDescending(n => n, StringComparer.Ordinal).ToList();
        var del = new List<string>();
        for (int i = 0; i < sorted.Count; i++)
        {
            bool tooMany = i >= KeepBackups;
            bool tooOld = DateTime.TryParseExact(sorted[i], "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var t) && (now - t).TotalDays > 60;
            if (tooMany || tooOld) del.Add(sorted[i]);
        }
        return del;
    }

    static void PruneBackups()
    {
        try
        {
            if (!Directory.Exists(BackupRoot)) return;
            var names = Directory.GetDirectories(BackupRoot).Select(d => Path.GetFileName(d)!).ToList();
            foreach (var n in BackupsToDelete(names, DateTime.Now)) { try { Directory.Delete(Path.Combine(BackupRoot, n), true); } catch { } }
        }
        catch { }
    }

    // Checks a backup folder BEFORE anything is installed from it. The folder is under %LocalAppData%, so it is only as trustworthy as the person's own
    // account; the elevated script therefore also copies it to an administrator-only folder and checks the catalog signatures there.
    // Returns "" when the folder looks like what DriverGuard saved: only real files and folders (no links), safe INF names, at least one INF and one catalog.
    internal static string ValidateBackup(string full)
    {
        try
        {
            string rootFull = Path.GetFullPath(BackupRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(full)) return "That backup is not in Move It's backup folder any more.";
            for (var d = new DirectoryInfo(full); d != null && (d.FullName.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).Length >= rootFull.Length; d = d.Parent)
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return "That backup folder is a link, so it was not used.";
            int infs = 0, cats = 0, count = 0;
            var eo = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
            foreach (var e in new DirectoryInfo(full).EnumerateFileSystemInfos("*", eo))
            {
                if (++count > 5000) return "That backup holds too many files to be a driver package.";
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) return "That backup contains a link, so it was not used.";
                if (e is FileInfo)
                {
                    if (e.Extension.Equals(".inf", StringComparison.OrdinalIgnoreCase)) { if (!SafeInfName.IsMatch(e.Name)) return "That backup contains an INF file with an unusual name, so it was not used."; infs++; }
                    else if (e.Extension.Equals(".cat", StringComparison.OrdinalIgnoreCase)) cats++;
                }
            }
            if (infs == 0) return "That backup holds no driver (INF) file.";
            if (cats == 0) return "That backup holds no signed driver catalog, so it was not used.";
            return "";
        }
        catch (Exception ex) { return "The backup could not be checked: " + ex.Message; }
    }

    // Puts a saved driver back (the folder from DriverHistoryEntry.BackupDir). Administrator question once. Returns "" when it worked, else one sentence.
    public static async Task<string> RestoreBackupAsync(string folder, CancellationToken ct)
    {
        try
        {
            string full = Path.GetFullPath(folder);
            string bad = ValidateBackup(full);
            if (bad.Length > 0) return bad;
            string dir = Path.Combine(Path.GetTempPath(), "MoveIt-drv-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string res = Path.Combine(dir, "res.txt");   // output only; the script travels in the command line (ElevatedPs)
                string q(string s) => ElevatedPs.Q(s);
                // Inside the elevated process: copy to a folder only administrators can write, check again for links, require a VALID signature on every
                // catalog, and only then let pnputil install from the copy (never from the user-writable original).
                string script = @"
$ErrorActionPreference='Stop'
$src=" + q(full) + "; $res=" + q(res) + @"; $st=''; $ok=$false
try {
  $st=Join-Path $env:ProgramData ('MoveIt-restore-'+[guid]::NewGuid().ToString('N'))
  New-Item -ItemType Directory -Path $st | Out-Null
  & icacls.exe $st /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' | Out-Null
  Copy-Item -Path (Join-Path $src '*') -Destination $st -Recurse
  foreach($f in Get-ChildItem -Path $st -Recurse -Force){ if($f.Attributes -band [IO.FileAttributes]::ReparsePoint){ throw 'link' } }
  $inf=@(Get-ChildItem -Path $st -Filter *.inf -Recurse -File); $cat=@(Get-ChildItem -Path $st -Filter *.cat -Recurse -File)
  if($inf.Count -eq 0 -or $cat.Count -eq 0){ throw 'incomplete' }
  foreach($c in $cat){ if((Get-AuthenticodeSignature -FilePath $c.FullName).Status -ne 'Valid'){ throw 'signature' } }
  & pnputil.exe /add-driver (Join-Path $st '*.inf') /install /subdirs | Out-Null
  if($LASTEXITCODE -eq 0 -or $LASTEXITCODE -eq 3010){ $ok=$true }
} catch {}
finally { if($st){ Remove-Item -LiteralPath $st -Recurse -Force -ErrorAction SilentlyContinue } }
if($ok){ 'OK' | Set-Content -Path $res } else { 'FAIL' | Set-Content -Path $res }";
                Process? p;
                try { p = AdminGate.Start(AdminOp.DriverRestore, script); }
                catch (System.ComponentModel.Win32Exception w) when (w.NativeErrorCode == 1223) { return "You did not allow Move It to make changes."; }
                if (p == null) return "The restore could not be started.";
                using (p) { try { await p.WaitForExitAsync(ct); } catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; } }
                return File.Exists(res) && (await File.ReadAllTextAsync(res, ct)).Contains("OK") ? "" : "Windows could not put the saved driver back. Use the restore point from before the update instead.";
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return "The restore failed: " + ex.Message; }
    }
}
