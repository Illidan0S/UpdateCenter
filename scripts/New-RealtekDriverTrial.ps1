#requires -Version 7.6
# One pinned trial, freshly signed in memory. Never export the private key.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Directory) { throw 'Choose a new trial directory.' }
$dir = (New-Item -ItemType Directory -Path $Directory).FullName
$entry = @{
    id='trial.realtek.8125'; vendor='Realtek'; deviceName='Realtek Gaming 2.5GbE Family Controller'; version='10.74.1128.2024'
    hardwareIds=@('PCI\VEN_10EC&DEV_8125&SUBSYS_7E161462&REV_05'); architectures=@('x64'); minimumWindowsBuild=26200
    sourceName='Realtek · Microsoft Update Catalog · INF'; packageType='cab-realtek-8125-v1'
    signerSubjects=@('CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US')
    sha256='5B4A1E0178293C1CAB285E7688EBF81B9F668A9C72D5E6696F0CA2D484F5A275'
    activeInfSha256='E565F9AB6A45B1A88AE80782B8F317C010910C7A16E29AE711A1E9AE66D98969'
    downloadUrl='https://catalog.s.download.windowsupdate.com/d/msdownload/update/driver/drvs/2026/01/2760c988-bb9c-4f02-9655-c6d0fc435be4_71251bebac0e675110f3da356e91574ca57b75d6.cab'
    releasePageUrl='https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=f846eece-3244-4c22-8c2d-6a311cd98d20'
}
$now = [DateTime]::UtcNow
$body = @{
    purpose='UpdateCenter.DriverCatalog.v1'; sequence=1
    issuedUtc=$now.ToString('o'); expiresUtc=$now.AddHours(24).ToString('o')
    catalog=@{schemaVersion=1;catalogVersion='realtek-trial-v1';entries=@($entry)}
}
$path = Join-Path $dir 'input.json'
[IO.File]::WriteAllText($path, ($body | ConvertTo-Json -Depth 10 -Compress))
$key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $pin = & (Join-Path $PSScriptRoot 'New-SignedDriverCatalog.ps1') -PayloadPath $path -OutputPath (Join-Path $dir 'trial.json') -SigningKey $key
    [IO.File]::WriteAllText((Join-Path $dir 'public.txt'), $pin)
    Write-Output "Local Realtek trial only. Expires $($body.expiresUtc)."
} finally { $key.Dispose() }
