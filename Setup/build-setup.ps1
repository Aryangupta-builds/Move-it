# Builds the BlueStacks-style MOVE-IT-Setup.exe. Run from the repo root:   powershell -File Setup\build-setup.ps1
# 1) publish the app  2) build the normal Inno installer (it becomes the "inner" installer)  3) wrap it in the custom setup window
$ErrorActionPreference = 'Stop'
dotnet publish MoveIt.csproj -c Release -o publish
iscc installer.iss /DPublishDir=publish                       # -> installer-out\MOVE-IT-Setup.exe
New-Item -ItemType Directory -Force Setup\inner | Out-Null
Copy-Item installer-out\MOVE-IT-Setup.exe Setup\inner\MOVE-IT-Setup-inner.exe -Force
dotnet publish Setup\MoveItSetup.csproj -c Release -o setup-out
Copy-Item setup-out\MOVE-IT-Setup.exe installer-out\MOVE-IT-Setup.exe -Force   # the custom window replaces the plain one for users
Write-Host "Done: installer-out\MOVE-IT-Setup.exe"
