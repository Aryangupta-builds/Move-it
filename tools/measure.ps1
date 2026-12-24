# Cold start and idle memory of an unpacked Move It folder. Close Move It first (also from the tray).
# Use:  powershell -ExecutionPolicy Bypass -File tools\measure.ps1 -Exe C:\path\MoveIt.exe
# Restart the PC before the first run to get a true cold start.
param([Parameter(Mandatory)][string]$Exe, [int]$Runs = 3, [int]$IdleSeconds = 30)
if (Get-Process MoveIt -ErrorAction SilentlyContinue) { Write-Host 'Move It is open. Close it first.'; exit 1 }
for ($i = 1; $i -le $Runs; $i++) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $Exe -PassThru
    while ($p.MainWindowHandle -eq 0 -and $sw.Elapsed.TotalSeconds -lt 60 -and -not $p.HasExited) { Start-Sleep -Milliseconds 50; $p.Refresh() }
    if ($p.HasExited -or $p.MainWindowHandle -eq 0) { Write-Host "Run ${i}: no window appeared."; exit 1 }
    $ms = $sw.ElapsedMilliseconds
    Start-Sleep -Seconds $IdleSeconds; $p.Refresh()
    "Run {0}: window after {1} ms, memory {2:N0} MB (private {3:N0} MB)" -f $i, $ms, ($p.WorkingSet64 / 1MB), ($p.PrivateMemorySize64 / 1MB)
    Stop-Process -Id $p.Id; Start-Sleep -Seconds 3
}
