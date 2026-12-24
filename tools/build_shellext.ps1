# Builds shellext\bin\MoveItMenu.dll (the Store edition's right-click menu). Needs Visual Studio with the C++ tools.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { Write-Host '::error::the Visual Studio C++ tools are not installed'; exit 1 }
$src = Join-Path $root 'shellext'
$out = Join-Path $src 'bin'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$cmd = "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" && cl /nologo /LD /O2 /EHsc /MT /W3 /DUNICODE /D_UNICODE `"$src\MoveItMenu.cpp`" /Fo`"$out\\`" /link /DEF:`"$src\MoveItMenu.def`" /OUT:`"$out\MoveItMenu.dll`" /IMPLIB:`"$out\MoveItMenu.lib`" ole32.lib shell32.lib shlwapi.lib user32.lib runtimeobject.lib"
# run through a .bat file: "cmd /c <text>" would strip quotes from a command that starts with one
$bat = Join-Path $out 'build.bat'
"@echo off`r`ncall $($cmd -replace ' && ', "`r`nif errorlevel 1 exit /b 1`r`n")" | Out-File $bat -Encoding oem
cmd /c "$bat"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (-not (Test-Path (Join-Path $out 'MoveItMenu.dll'))) { Write-Host '::error::MoveItMenu.dll was not built'; exit 1 }
