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

    // Looks for driver updates. Honours the Windows setting that leaves drivers out of Windows Update, and the person's ignore list.
    // Throws with a readable message when Windows Update cannot be asked.
    public static Task<DriverScan> ScanAllAsync(CancellationToken ct) => DriverWuaNative.ScanAllAsync(ct);   // every edition: the Windows Update Agent is asked directly (read only), no PowerShell

    // The old call: only what can be installed. Empty when Windows is set to leave drivers out, so the automatic mode never installs against that choice.
    public static async Task<List<DriverItem>> ScanAsync(CancellationToken ct) => (await ScanAllAsync(ct)).Offered;

    // Installs the chosen drivers with administrator rights (UAC question). restorePoint = make a Windows restore point first.
    public static async Task<DriverResult> InstallAsync(IEnumerable<string> ids, bool restorePoint, CancellationToken ct)
    {
        var good = ids.Where(i => Guid.IsMatch(i)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();   // only real GUIDs ever reach the script
        if (good.Count == 0) return new(false, false, 0, 0, "Nothing to install.", new());
        string dir = Path.Combine(Path.GetTempPath(), "MoveIt-drv-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string outFile = Path.Combine(dir, "result.json");   // output only: the script itself goes in the command line (ElevatedPs), never into a file in %TEMP%
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference='Stop'");
        sb.AppendLine("$out=" + ElevatedPs.Q(outFile));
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
        try
        {
            Process? p;
            try { p = AdminGate.Start(AdminOp.DriverInstall, sb.ToString()); }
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
