# Builds the custom MOVE-IT-Setup.exe locally. Run from the repo root:   powershell -File installer\setup-window\build-setup.ps1
# (GitHub Actions does the same steps in .github/workflows/build.yml)
# 1) publish the app  2) build the normal Inno installer (it becomes the "inner" installer)  3) wrap it in the custom setup window
$ErrorActionPreference = 'Stop'
dotnet publish MoveIt.csproj -c Release -r win-x64 -p:Platform=x64 --self-contained true -o publish
if ($LASTEXITCODE -ne 0) { throw 'app publish failed' }
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (-not (Test-Path $iscc)) { $iscc = 'iscc' }
& $iscc "/DPublishDir=$PWD\publish" installer\installer.iss                 # -> inner-out\MOVE-IT-Inner.exe (plain Inno, never shipped)
if ($LASTEXITCODE -ne 0) { throw 'inno failed' }
New-Item -ItemType Directory -Force installer\setup-window\inner | Out-Null
Copy-Item inner-out\MOVE-IT-Inner.exe installer\setup-window\inner\MOVE-IT-Setup-inner.exe -Force
$root = (Resolve-Path publish).Path
$files = Get-ChildItem publish -Recurse -File
$total = ($files | Measure-Object Length -Sum).Sum
@("$total") + ($files | ForEach-Object { "$($_.Length)|$($_.FullName.Substring($root.Length + 1))" }) | Out-File installer\setup-window\inner\size.txt -Encoding ascii
(Select-String -Path installer\installer.iss -Pattern '#define AppVer "([^"]+)"').Matches[0].Groups[1].Value | Out-File installer\setup-window\inner\version.txt -Encoding ascii -NoNewline
dotnet publish installer\setup-window\MoveItSetup.csproj -c Release -r win-x64 -o setup-out
if ($LASTEXITCODE -ne 0) { throw 'setup window build failed' }
New-Item -ItemType Directory -Force installer-out | Out-Null
Copy-Item setup-out\MOVE-IT-Setup.exe installer-out\MOVE-IT-Setup.exe -Force   # the custom window is the only file for users
Write-Host "Done: installer-out\MOVE-IT-Setup.exe"
Write-Host "Preview screenshots (optional):  installer-out\MOVE-IT-Setup.exe --shot shots"
