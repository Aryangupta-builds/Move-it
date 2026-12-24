using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using System.Text.Json;

namespace MoveIt;

// Driver update rules for the Windows Update driver list.
//  1. Windows can be set NOT to include drivers with Windows Update (Group Policy "ExcludeWUDriversInQualityUpdate", or the device-installation
//     setting "SearchOrderConfig = 0"). The Windows Update agent ignores these settings and still lists drivers, so Move It reads them itself
//     and respects the choice: it offers nothing and says why.
//  2. "Ignore this update": the update id is remembered by Move It (driver-ignore.json) and, when Move It runs as administrator, also hidden
//     inside Windows Update, so Windows stops offering it too. Ignoring can be undone.
public static class DriverPolicy
{
    static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    // Same two checks as below, read straight from the registry (read only, no PowerShell). Used by the Store edition. Unknown = false.
    public static bool UpdatesDisabledNative()
    {
        try { if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", null) is int a && a == 1) return true; } catch { }
        try { if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching", "SearchOrderConfig", null) is int b && b == 0) return true; } catch { }
        return false;
    }

    // true = Windows is set to leave drivers out of Windows Update. Unknown (policy cannot be read) = false, so the old behaviour stays.
    public static async Task<bool> UpdatesDisabledAsync(CancellationToken ct)
    {
        const string script = @"
$d=$false
try { $v=(Get-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' -Name 'ExcludeWUDriversInQualityUpdate' -ErrorAction Stop).ExcludeWUDriversInQualityUpdate; if($v -eq 1){ $d=$true } } catch {}
try { $v=(Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching' -Name 'SearchOrderConfig' -ErrorAction Stop).SearchOrderConfig; if($v -eq 0){ $d=$true } } catch {}
if($d){ 'DISABLED' } else { 'ENABLED' }
";
        try
        {
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Encode(script) }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return false;
            var o = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromSeconds(20));
            try { await p.WaitForExitAsync(to.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; return false; }
            return (await o).Contains("DISABLED", StringComparison.Ordinal);
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }
}

// The list of ignored update ids, kept in %LocalAppData%\MoveIt\driver-ignore.json
public static class DriverIgnore
{
    static readonly string Store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "driver-ignore.json");
    static readonly object Gate = new();

    public static HashSet<string> Load()
    {
        lock (Gate)
        {
            try { return File.Exists(Store) ? new HashSet<string>(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Store)) ?? new(), StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase); }
            catch { return new(StringComparer.OrdinalIgnoreCase); }
        }
    }

    public static void Set(string id, bool ignored)
    {
        lock (Gate)
        {
            var s = Load();
            if (ignored) s.Add(id); else s.Remove(id);
            try { Directory.CreateDirectory(Path.GetDirectoryName(Store)!); File.WriteAllText(Store, JsonSerializer.Serialize(s.OrderBy(x => x).ToList())); } catch { }
        }
    }

    // Also hides (or shows again) the update inside Windows Update. Needs administrator rights; without them only Move It's own list changes.
    // Returns an empty string when Windows Update was changed, otherwise one honest sentence.
    public static async Task<string> SetAsync(string id, bool ignored, CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$")) return "Not a Windows Update id.";
        Set(id, ignored);
        if (StoreEdition.IsStore) return "Done inside Move It. The Microsoft Store edition does not change Windows Update itself.";
        if (!DriverEngine.IsAdmin()) return "Done inside Move It. Move It does not run as administrator, so Windows Update itself was not changed.";
        string script = @"
$ErrorActionPreference='Stop'
$s=New-Object -ComObject Microsoft.Update.Session
$r=$s.CreateUpdateSearcher().Search(""IsInstalled=0 and Type='Driver' and IsHidden=" + (ignored ? 0 : 1) + @""")
$f=$false
foreach($u in $r.Updates){ if($u.Identity.UpdateID -eq '" + id + @"'){ $u.IsHidden=" + (ignored ? "$true" : "$false") + @"; $f=$true } }
if($f){ 'OK' } else { 'NOTFOUND' }
";
        try
        {
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Encode(script) }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi); if (p == null) return "PowerShell could not be started. Done inside Move It only.";
            var o = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromMinutes(2));
            try { await p.WaitForExitAsync(to.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; return "Windows Update did not answer in time. Done inside Move It only."; }
            return (await o).Contains("OK", StringComparison.Ordinal) ? "" : "Windows Update no longer lists this update. Done inside Move It.";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return "Windows Update could not be changed (" + ex.Message + "). Done inside Move It only."; }
    }

    static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
}
