# Authenticode-signs one file. Does nothing when the SIGNING_CERT_PFX secret (base64 of a .pfx) is not set.
param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
if (-not $env:SIGNING_CERT_PFX) { Write-Host "No signing certificate: $Path stays unsigned."; exit 0 }
$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $signtool) { throw 'signtool.exe not found' }
$pfx = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString() + '.pfx')
try {
    [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:SIGNING_CERT_PFX))
    & $signtool.FullName sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f $pfx /p $env:SIGNING_CERT_PASSWORD $Path
    if ($LASTEXITCODE -ne 0) { throw "signing failed for $Path" }
}
finally { Remove-Item $pfx -Force -ErrorAction SilentlyContinue }
