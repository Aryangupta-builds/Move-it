# Run in PowerShell: powershell -File tools\build.ps1  (works from any folder: it goes to the repo root first). Saves the full output to build.log so you can paste the errors into a bug report.
Set-Location (Split-Path -Parent $PSScriptRoot)
dotnet build MoveIt.csproj -c Release -p:Platform=x64 2>&1 | Tee-Object -FilePath build.log
$buildExit = $LASTEXITCODE
Write-Host "`nErrors only:"; Select-String -Path build.log -Pattern ' error ' | ForEach-Object { $_.Line } | Sort-Object -Unique
# After a good build: start the app and check that its window really opens (writes run-check.txt). Skip with: -NoRun
if ($buildExit -eq 0 -and $args -notcontains '-NoRun') {
  $exe = Get-ChildItem -Path bin -Recurse -Filter MoveIt.exe -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if ($exe) { & "$PSScriptRoot\run-check.ps1" -Exe $exe.FullName } else { Write-Host 'Build ok, but no bin\...\MoveIt.exe was found to test.' }
}
