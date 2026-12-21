# Authenticode-signs one file with the SIGNING_CERT_PFX secret (base64 of a .pfx) and SIGNING_CERT_PASSWORD.
# Without -Require (ordinary builds) a missing certificate is a friendly skip. With -Require (releases) it is an error: a release is never published unsigned.
param([Parameter(Mandatory)][string]$Path, [switch]$Require)
$ErrorActionPreference = 'Stop'
if (-not $env:SIGNING_CERT_PFX -or -not $env:SIGNING_CERT_PASSWORD) {
    if ($Require) { throw "Signing is required but SIGNING_CERT_PFX / SIGNING_CERT_PASSWORD are not both set: $Path would be unsigned." }
    Write-Host "No signing certificate: $Path stays unsigned."; exit 0
}
$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $signtool) { throw 'signtool.exe not found' }
$pfx = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString() + '.pfx')
try {
    [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:SIGNING_CERT_PFX))
    & $signtool.FullName sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f $pfx /p $env:SIGNING_CERT_PASSWORD $Path
    if ($LASTEXITCODE -ne 0) { throw "signing failed for $Path" }
    # verify the Authenticode policy chain right away: a file that does not verify is never hashed or released
    & $signtool.FullName verify /pa /v $Path
    if ($LASTEXITCODE -ne 0) { throw "signtool verify /pa failed for $Path (the certificate chain is not trusted or the signature is broken)" }
}
finally { Remove-Item $pfx -Force -ErrorAction SilentlyContinue }
