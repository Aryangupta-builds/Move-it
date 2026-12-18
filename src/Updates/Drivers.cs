using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoveIt;

public sealed record DriverItem(string Id, string Title, string Maker, string Model, string Class, string Date, long Size,
    string Provider = "", string CurrentVersion = "", string CurrentDate = "", bool Hidden = false);
// what one scan found: offered = can be installed, ignored = ignored by the person (Move It list) or hidden in Windows Update, disabled = Windows is set to leave drivers out
public sealed record DriverScan(List<DriverItem> Offered, List<DriverItem> Ignored, bool Disabled);
public sealed record DriverResult(bool Ok, bool Reboot, int Installed, int Failed, string Error, List<string> Lines);

// Driver updates for THIS laptop, Windows only. Uses the Windows Update agent (the same source as Settings > Windows Update > Optional updates),
// so only drivers that Microsoft has published for this exact hardware are offered. Nothing is downloaded from anywhere else.
// Scanning needs no administrator. Installing does: the install script is started with the normal Windows UAC question and its result is read from a temp file.
public static class DriverEngine
{
    static readonly Regex Guid = new(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.Compiled);

    public static bool IsAdmin()
    {
        try { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); } catch { return false; }
    }

    static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    // Searches visible AND hidden driver updates (hidden ones are shown as "ignored" so the person can bring them back), and reads the driver
    // that is installed now for the same hardware ID (so the page can show "installed version -> new version").
    const string ScanScript = @"
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$s=New-Object -ComObject Microsoft.Update.Session
$q=$s.CreateUpdateSearcher()
$all=@()
foreach($h in 0,1){
  try { $r=$q.Search(""IsInstalled=0 and Type='Driver' and IsHidden=$h"") } catch { if($h -eq 0){ throw }; continue }
  foreach($u in $r.Updates){ $all+=[pscustomobject]@{ U=$u; H=$h } }
}
$inst=@(); try { $inst=@(Get-CimInstance Win32_PnPSignedDriver | Select-Object HardWareID,DriverVersion,DriverDate) } catch {}
$o=@()
foreach($x in $all){
  $u=$x.U
  $d=''; try{ if($u.DriverVerDate){ $d=$u.DriverVerDate.ToString('yyyy-MM-dd') } }catch{}
  $hw=''; try{ if($u.DriverHardwareID){ $hw=[string]$u.DriverHardwareID } }catch{}
  $cv=''; $cd=''
  if($hw -and $inst.Count -gt 0){
    $m=$inst | Where-Object { $_.HardWareID -eq $hw } | Select-Object -First 1
    if($m){ $cv=[string]$m.DriverVersion; if($m.DriverDate){ try{ $cd=([datetime]$m.DriverDate).ToString('yyyy-MM-dd') }catch{} } }
  }
  $o+=[pscustomobject]@{ Id=$u.Identity.UpdateID; Title=[string]$u.Title; Maker=[string]$u.DriverManufacturer; Model=[string]$u.DriverModel; Class=[string]$u.DriverClass; Date=$d; Size=[int64]$u.MaxDownloadSize; Provider=[string]$u.DriverProvider; CurVer=$cv; CurDate=$cd; Hidden=[int]$x.H }
}
ConvertTo-Json -InputObject @($o) -Compress
";

    // Looks for driver updates. Honours the Windows setting that leaves drivers out of Windows Update, and the person's ignore list.
    // Throws with a readable message when Windows Update cannot be asked.
    public static async Task<DriverScan> ScanAllAsync(CancellationToken ct)
    {
        if (await DriverPolicy.UpdatesDisabledAsync(ct)) return new(new(), new(), true);
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Encode(ScanScript) }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("PowerShell could not be started.");
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromMinutes(4));
        try { await p.WaitForExitAsync(to.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; throw new TimeoutException("Windows Update did not answer in time. Check your internet connection and try again."); }
        var text = (await o).Trim(); var err = (await e).Trim();
        if (p.ExitCode != 0 || text.Length == 0) throw new InvalidOperationException(err.Length > 0 ? err.Split('\n')[0].Trim() : "Windows Update could not be asked for drivers.");
        var ignoreIds = DriverIgnore.Load();
        var offered = new List<DriverItem>(); var ignored = new List<DriverItem>();
        using var doc = JsonDocument.Parse(text);
        foreach (var x in doc.RootElement.EnumerateArray())
        {
            string S(string k) => x.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            long size = x.TryGetProperty("Size", out var sz) && sz.TryGetInt64(out var n) ? n : 0;
            bool hidden = x.TryGetProperty("Hidden", out var hv) && hv.ValueKind == JsonValueKind.Number && hv.GetInt32() == 1;
            var id = S("Id"); if (!Guid.IsMatch(id)) continue;
            var it = new DriverItem(id, S("Title"), S("Maker"), S("Model"), S("Class"), S("Date"), size, S("Provider"), S("CurVer"), S("CurDate"), hidden);
            if (hidden || ignoreIds.Contains(id)) ignored.Add(it); else offered.Add(it);
        }
        return new(offered, ignored, false);
    }

    // The old call: only what can be installed. Empty when Windows is set to leave drivers out, so the automatic mode never installs against that choice.
    public static async Task<List<DriverItem>> ScanAsync(CancellationToken ct) => (await ScanAllAsync(ct)).Offered;

    // Installs the chosen drivers with administrator rights (UAC question). restorePoint = make a Windows restore point first.
    public static async Task<DriverResult> InstallAsync(IEnumerable<string> ids, bool restorePoint, CancellationToken ct)
    {
        var good = ids.Where(i => Guid.IsMatch(i)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();   // only real GUIDs ever reach the script
        if (good.Count == 0) return new(false, false, 0, 0, "Nothing to install.", new());
        string dir = Path.Combine(Path.GetTempPath(), "MoveIt-drv-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string outFile = Path.Combine(dir, "result.json"), ps1 = Path.Combine(dir, "install.ps1");
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference='Stop'");
        sb.AppendLine("$out='" + outFile.Replace("'", "''") + "'");
        sb.AppendLine("try {");
        sb.AppendLine("$ids=@(" + string.Join(",", good.Select(g => "'" + g + "'")) + ")");
        if (restorePoint) sb.AppendLine("try { Enable-ComputerRestore -Drive \"$env:SystemDrive\\\"; Checkpoint-Computer -Description 'Move It: before driver update' -RestorePointType MODIFY_SETTINGS } catch {}");
        sb.AppendLine(@"
$s=New-Object -ComObject Microsoft.Update.Session
$r=$s.CreateUpdateSearcher().Search(""IsInstalled=0 and Type='Driver' and IsHidden=0"")
$col=New-Object -ComObject Microsoft.Update.UpdateColl
foreach($u in $r.Updates){ if($ids -contains $u.Identity.UpdateID){ if(-not $u.EulaAccepted){ $u.AcceptEula() }; [void]$col.Add($u) } }
if($col.Count -eq 0){ throw 'The selected drivers are not offered by Windows Update any more.' }
$d=$s.CreateUpdateDownloader(); $d.Updates=$col; [void]$d.Download()
$i=$s.CreateUpdateInstaller(); $i.Updates=$col; $res=$i.Install()
$items=@(); for($k=0;$k -lt $col.Count;$k++){ $items+=[pscustomobject]@{ Title=[string]$col.Item($k).Title; Code=[int]$res.GetUpdateResult($k).ResultCode } }
[pscustomobject]@{ Ok=$true; Reboot=[bool]$res.RebootRequired; Items=$items } | ConvertTo-Json -Depth 4 -Compress | Set-Content -Path $out -Encoding UTF8
} catch { [pscustomobject]@{ Ok=$false; Error=[string]$_.Exception.Message } | ConvertTo-Json -Compress | Set-Content -Path $out -Encoding UTF8 }");
        await File.WriteAllTextAsync(ps1, sb.ToString(), new UTF8Encoding(true), ct);
        try
        {
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            psi.Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{ps1}\"";   // plain string: ShellExecute (runas) does not use ArgumentList
            Process? p;
            try { p = Process.Start(psi); }
            catch (System.ComponentModel.Win32Exception w) when (w.NativeErrorCode == 1223) { return new(false, false, 0, 0, "You did not allow Move It to make changes (Windows question was cancelled).", new()); }
            if (p == null) return new(false, false, 0, 0, "The installer could not be started.", new());
            using (p)
            {
                try { await p.WaitForExitAsync(ct); }
                catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
            }
            if (!File.Exists(outFile)) return new(false, false, 0, 0, "Windows did not report a result. Open Settings > Windows Update to see what happened.", new());
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(outFile, ct));
            var root = doc.RootElement;
            if (!(root.TryGetProperty("Ok", out var ok) && ok.GetBoolean()))
                return new(false, false, 0, 0, root.TryGetProperty("Error", out var er) ? er.GetString() ?? "Unknown error" : "Unknown error", new());
            int inst = 0, fail = 0; var lines = new List<string>();
            foreach (var it in root.GetProperty("Items").EnumerateArray())
            {
                int code = it.GetProperty("Code").GetInt32(); string t = it.GetProperty("Title").GetString() ?? "";
                if (code == 2 || code == 3) { inst++; lines.Add("Installed: " + t); } else { fail++; lines.Add("Not installed: " + t); }
            }
            return new(true, root.TryGetProperty("Reboot", out var rb) && rb.GetBoolean(), inst, fail, "", lines);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
