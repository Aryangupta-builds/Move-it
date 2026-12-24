using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoveIt;

// Phase 7: how a disk change reaches administrator rights, in BOTH editions.
//  - The person says yes in Move It (preview + backup box), then Windows asks once (the normal UAC question). Move It itself never runs as administrator
//    and never asks Windows for it by itself: the question appears only after the person pressed the button.
//  - The script travels in the command line (-EncodedCommand), see ElevatedPs.cs. Nothing the administrator process runs is read from a folder a normal process can write to.
//  - The answer comes back through a named pipe that Move It opened, not through a file the administrator process writes into the user's temp folder
//    (a normal process could have put a link there, and the administrator process would then overwrite whatever the link points to).
//  - Only checked values reach the script (numbers, one drive letter, a label of letters / digits / space / - / _, a SID, a pipe name). Never text from another device.
internal static class DiskElevated
{
    public static readonly Regex PipeRx = new("^moveit-disk-[0-9a-f]{32}$");
    public static string NewPipeName() => "moveit-disk-" + Guid.NewGuid().ToString("N");

    /// PowerShell: send one object (as JSON) to Move It's pipe. Part of every disk script; it never throws.
    public const string SendFunction = @"
function Send($o) {
  try {
    $j = ($o | ConvertTo-Json -Compress)
    $c = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipe, [System.IO.Pipes.PipeDirection]::Out)
    $c.Connect(30000)
    $w = New-Object System.IO.StreamWriter($c, (New-Object System.Text.UTF8Encoding($false)))
    $w.Write($j); $w.Flush(); $w.Dispose()
  } catch {}
}";

    /// Starts the script as administrator (the Windows question) and returns what it sent back. Json == null: nothing came back, Error says why in plain words.
    /// Not cancellable once the script runs: a half-finished shrink must be able to finish or roll back.
    public static async Task<(string? Json, string Error)> RunAsync(AdminOp op, string script, string pipeName)
    {
        if (!PipeRx.IsMatch(pipeName)) throw new ArgumentException("bad pipe name");
        if (!ElevatedPs.Fits(script)) return (null, "The disk step is too long to start. Nothing was changed.");
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var connected = server.WaitForConnectionAsync();
        _ = connected.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);   // a cancelled wait must not surface later
        Process? pr;
        try { pr = AdminGate.Start(op, script); }
        catch (System.ComponentModel.Win32Exception w) when (w.NativeErrorCode == 1223) { return (null, "You did not allow Move It to make changes (the Windows question was cancelled). Nothing was changed."); }
        if (pr == null) return (null, "The disk step could not be started. Nothing was changed.");
        using (pr) await pr.WaitForExitAsync();
        var first = await Task.WhenAny(connected, Task.Delay(TimeSpan.FromSeconds(8)));
        if (first != connected || connected.Status != TaskStatus.RanToCompletion)
            return (null, "Windows did not report a result. Open Disk Management to see what state the disk is in.");
        try
        {
            using var rd = new StreamReader(server, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            string json = await rd.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
            return json.Length > 0 ? (json, "") : (null, "Windows did not report a result. Open Disk Management to see what state the disk is in.");
        }
        catch { return (null, "Windows did not report a readable result. Open Disk Management to see what state the disk is in."); }
    }
}

public sealed record ShrinkResult(bool Ok, string Message, long NewSize);

public static class ShrinkRunner
{
    static readonly Regex LetterRx = new("^[A-Z]$");

    // The checks that must pass before a partition is resized (the same ones as the new-drive script in MigrationPlacement.cs):
    // right disk, not a recovery / system partition, BitLocker clearly off, Windows agrees with the size, enough free space stays.
    const string Guard = @"
  $p=Get-Partition -DriveLetter $src
  if ($p.DiskNumber -ne $disk) { throw 'The drive is no longer on the disk that was shown to you. Nothing was changed.' }
  if ($p.Type -in 'Recovery','System','Reserved') { throw 'That is a recovery or system partition. Nothing was changed.' }
  $bl='Unknown'
  try { $b=Get-BitLockerVolume -MountPoint ($src+':') -ErrorAction Stop; if ($b.VolumeStatus -eq 'FullyDecrypted' -and $b.ProtectionStatus -eq 'Off') { $bl='Off' } else { $bl='On' } }
  catch { try { $t=(& manage-bde.exe -status ($src+':') 2>&1 | Out-String); if ($t -match 'Fully Decrypted') { $bl='Off' } elseif ($t -match 'Encrypt|Protection On|Locked') { $bl='On' } } catch {} }
  if ($bl -ne 'Off') { throw ('BitLocker is on, or its state could not be read, for ' + $src + ': Move It does not resize it. Nothing was changed.') }
  $sup=Get-PartitionSupportedSize -DriveLetter $src
  $newSz=[int64]$p.Size - $shrink
  if ($newSz -lt [int64]$sup.SizeMin) { throw 'Windows cannot make this drive that much smaller (files that cannot be moved are in the way). Nothing was changed.' }
  $v=Get-Volume -DriveLetter $src
  if (([int64]$v.SizeRemaining - $shrink) -lt $keepAfter) { throw 'Too little free space would be left on this drive. Nothing was changed.' }";

    /// Everything that reaches the script is a number, one letter or the pipe name. It resizes ONE partition and does nothing else: no delete, no format, no new partition.
    public static string BuildScript(ShrinkProposal s, string pipeName)
    {
        if (!LetterRx.IsMatch(s.Letter)) throw new ArgumentException("bad drive letter");
        if (!DiskElevated.PipeRx.IsMatch(pipeName)) throw new ArgumentException("bad pipe name");
        if (s.Disk < 0 || s.Bytes < (1L << 30) || s.KeepFree < 0) throw new ArgumentException("bad size");
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference='Stop'");
        sb.AppendLine("$pipe='" + pipeName + "'");
        sb.AppendLine(DiskElevated.SendFunction);
        sb.AppendLine("$disk=" + s.Disk + "; $src='" + s.Letter + "'; $shrink=" + s.Bytes + "; $keepAfter=" + s.KeepFree);
        sb.AppendLine(@"$step='check'
try {
  $d=Get-Disk -Number $disk
  if ($d.IsOffline -or $d.IsReadOnly) { throw 'The disk is offline or read-only.' }" + Guard + @"
  $step='shrink'
  Resize-Partition -DriveLetter $src -Size $newSz
  $after=[int64](Get-Partition -DriveLetter $src).Size
  Send ([pscustomobject]@{ Ok=$true; NewSize=$after; Error='' })
} catch {
  $msg=[string]$_.Exception.Message
  Send ([pscustomobject]@{ Ok=$false; NewSize=0; Error=($msg + ' (step: ' + $step + ')') })
}");
        return sb.ToString();
    }

    public static async Task<ShrinkResult> RunAsync(ShrinkProposal s)
    {
        if (!StoreEdition.Allows(StoreFeature.DiskChange)) return new(false, StoreEdition.Explain(StoreFeature.DiskChange) + " Nothing was changed.", 0);
        string pipe = DiskElevated.NewPipeName();
        var (json, err) = await DiskElevated.RunAsync(AdminOp.DiskShrink, BuildScript(s, pipe), pipe);
        if (json == null) return new(false, err, 0);
        try
        {
            using var doc = JsonDocument.Parse(json); var r = doc.RootElement;
            bool ok = r.GetProperty("Ok").GetBoolean();
            string e = r.TryGetProperty("Error", out var x) ? x.GetString() ?? "" : "";
            long size = r.TryGetProperty("NewSize", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt64() : 0;
            return ok ? new(true, "", size) : new(false, e, 0);
        }
        catch (Exception) { return new(false, "Windows did not report a readable result. Open Disk Management to see what state the disk is in.", 0); }
    }
}
