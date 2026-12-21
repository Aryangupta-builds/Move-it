# Start MoveIt.exe the way a person would, and report WHY it does nothing if it does nothing.
#   powershell -ExecutionPolicy Bypass -File tools\run-check.ps1
#   powershell -ExecutionPolicy Bypass -File tools\run-check.ps1 -Exe "C:\path\to\MoveIt.exe"
# It writes everything to run-check.txt (repo root). Paste that file into a bug report if the app still does not open.
param([string]$Exe = "")
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path -Parent $PSScriptRoot)
$report = New-Object System.Collections.Generic.List[string]
function Say($t) { Write-Host $t; $report.Add([string]$t) }

# ---- 1. find the exe (newest MoveIt.exe in publish\ or bin\)
if (-not $Exe) {
  $found = Get-ChildItem -Recurse -Filter MoveIt.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\(obj|installer|setup-out|node_modules)\\' } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if ($found) { $Exe = $found.FullName }
}
if (-not $Exe -or -not (Test-Path $Exe)) { Say "NO MoveIt.exe found. Build first: powershell -File tools\build.ps1"; $report | Out-File run-check.txt; exit 2 }
$dir = Split-Path -Parent $Exe
Say "== Move It run-check  $(Get-Date)"
Say "exe: $Exe  ($([math]::Round((Get-Item $Exe).Length/1MB,1)) MB, built $((Get-Item $Exe).LastWriteTime))"
Say "Windows: $([Environment]::OSVersion.VersionString)   64-bit OS: $([Environment]::Is64BitOperatingSystem)"

# ---- 2. files a self-contained WinUI 3 app must have next to the exe
Say "`n== files next to the exe"
foreach ($f in 'MoveIt.dll','MoveIt.runtimeconfig.json','MoveIt.deps.json','MoveIt.pri','Microsoft.WindowsAppRuntime.dll','Microsoft.ui.xaml.dll','coreclr.dll','hostfxr.dll','hostpolicy.dll') {
  $p = Join-Path $dir $f
  if (Test-Path $p) { Say "  ok       $f" } else { Say "  MISSING  $f   <<<<" }
}
if (Test-Path (Join-Path $dir 'Assets\logo.ico')) { Say "  ok       Assets\logo.ico" } else { Say "  MISSING  Assets\logo.ico   <<<<" }

# ---- 3. Smart App Control / SmartScreen / downloaded-file mark (Windows silently blocks unsigned apps with these)
Say "`n== Windows protection"
try {
  $sac = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' -ErrorAction Stop).VerifiedAndReputablePolicyState
  $txt = switch ($sac) { 0 { 'OFF' } 1 { 'ON (blocks unsigned apps - this can make an exe do nothing)  <<<<' } 2 { 'EVALUATION' } default { "unknown ($sac)" } }
  Say "  Smart App Control: $txt"
} catch { Say "  Smart App Control: not present on this Windows" }
$zone = Get-Content -LiteralPath $Exe -Stream Zone.Identifier -ErrorAction SilentlyContinue
if ($zone) { Say "  The exe is marked 'downloaded from the internet' (Zone.Identifier). Unblocking it now."; Get-ChildItem $dir -Recurse -File | Unblock-File -ErrorAction SilentlyContinue } else { Say "  No downloaded-file mark." }

# ---- 4. stop old copies: a copy that is already running makes a new start end at once
$old = Get-Process MoveIt -ErrorAction SilentlyContinue
if ($old) { Say "`nAn old MoveIt.exe is running (pid $($old.Id -join ', ')). Closing it so the test is clean."; $old | Stop-Process -Force; Start-Sleep 1 }

$t0 = Get-Date
$logDir = Join-Path $env:LOCALAPPDATA 'MoveIt'
Remove-Item (Join-Path $logDir 'startup.log') -ErrorAction SilentlyContinue

# ---- 5. smoke test: builds the real window and checks it (exit 0 = OK)
Say "`n== test 1: --smoketest (opens the real window, checks it, closes)"
$p = Start-Process -FilePath $Exe -ArgumentList '--smoketest' -PassThru
$null = $p.Handle
if (-not $p.WaitForExit(120000)) { $p.Kill(); Say "  RESULT: HUNG (no answer in 120 s)" } else { Say "  exit code: $($p.ExitCode)  (0 = window opened fine)" }
$smoke = Join-Path $logDir 'smoke.txt'
if (Test-Path $smoke) { Say "  smoke.txt: $(Get-Content $smoke -Raw)" } else { Say "  smoke.txt was not written: the app died before it could test itself" }

# ---- 6. normal start, like double-clicking
Say "`n== test 2: normal start (like a double click)"
$p2 = Start-Process -FilePath $Exe -PassThru
$null = $p2.Handle
$title = ''
for ($i = 0; $i -lt 40; $i++) {
  Start-Sleep -Milliseconds 500
  if ($p2.HasExited) { break }
  $p2.Refresh()
  if ($p2.MainWindowHandle -ne 0) { $title = $p2.MainWindowTitle; break }
}
if ($p2.HasExited) { Say "  RESULT: the process ENDED by itself, exit code $($p2.ExitCode)  <<<<" }
elseif ($title) { Say "  RESULT: OK - a window titled '$title' is open. Move It starts fine." }
else { Say "  RESULT: process is running but has NO window after 20 s  <<<<" }

# ---- 7. what the app wrote
Say "`n== startup.log (what the app did, last 40 lines)"
$sl = Join-Path $logDir 'startup.log'
if (Test-Path $sl) { Get-Content $sl -Tail 40 | ForEach-Object { Say "  $_" } } else { Say "  EMPTY - not one line of Move It code ran. Windows blocked the exe, or a .NET / Windows App runtime file is missing (see the sections above and below)  <<<<" }
$cl = Join-Path $logDir 'crash.log'
if (Test-Path $cl) { Say "`n== crash.log (last 60 lines)"; Get-Content $cl -Tail 60 | ForEach-Object { Say "  $_" } }

# ---- 8. what Windows wrote
Say "`n== Windows Event Log since the test began"
try {
  Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $t0 } -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -match 'MoveIt' } | Select-Object -First 6 |
    ForEach-Object { Say "  [$($_.ProviderName) $($_.Id)] $($_.Message.Substring(0, [Math]::Min(700, $_.Message.Length)).Replace("`r",' ').Replace("`n",' | '))" }
  Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-CodeIntegrity/Operational'; StartTime = $t0 } -ErrorAction SilentlyContinue |
    Where-Object { $_.Id -in 3033,3034,3076,3077,3089 } | Select-Object -First 6 |
    ForEach-Object { Say "  [CodeIntegrity $($_.Id)  <<<< Windows blocked a file] $($_.Message.Substring(0, [Math]::Min(500, $_.Message.Length)).Replace("`r",' ').Replace("`n",' | '))" }
} catch { Say "  (could not read the event log: $($_.Exception.Message))" }

Get-Process MoveIt -ErrorAction SilentlyContinue | Stop-Process -Force
$report | Out-File (Join-Path (Get-Location) 'run-check.txt') -Encoding utf8
Write-Host "`nSaved: $(Join-Path (Get-Location) 'run-check.txt')"
