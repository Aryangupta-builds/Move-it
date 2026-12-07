# Run in PowerShell: powershell -File tools\build.ps1  (works from any folder: it goes to the repo root first). Saves the full output to build.log so you can paste the errors to Claude.
Set-Location (Split-Path -Parent $PSScriptRoot)
dotnet build MoveIt.csproj -c Release -p:Platform=x64 2>&1 | Tee-Object -FilePath build.log
Write-Host "`nErrors only:"; Select-String -Path build.log -Pattern ' error ' | ForEach-Object { $_.Line } | Sort-Object -Unique
